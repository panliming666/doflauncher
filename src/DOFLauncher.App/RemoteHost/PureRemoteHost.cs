using System.Diagnostics;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using CN100.Transport;
using DOFLauncher.Core;

namespace DOFLauncher.RemoteHost;

internal static class PureRemoteHost
{
    internal static async Task<int> CheckClientAsync(string root, bool pingBridge)
    {
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        try {
            var paths = new RemoteLaunchPaths(root);
            paths.Validate();
            _ = ConnectionSettingsStore.ParseConnection(File.ReadAllBytes(paths.Endpoint));
            long? readyMs = null;
            if (pingBridge)
            {
                if (GameAdapter.IsGameRunning(root)) throw new InvalidOperationException("请退出正在运行的测试客户端再进行桥接自检。");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var timer = Stopwatch.StartNew();
                using var bridge = new LocalGameBridge(paths.Bridge, paths.BridgeDirectory, paths.Client);
                await bridge.ReadyAsync(timeout.Token);
                readyMs = timer.ElapsedMilliseconds;
            }
            await output.WriteLineAsync("CN100_CHECK " + JsonSerializer.Serialize(new {
                ok = true, source = paths.UsesBundledBridge ? "launcher" : "legacy", readyMs,
                message = pingBridge ? "本机组件就绪检查通过，未发起登录。" : "远程客户端与桥接组件路径有效（只读检查）。" }));
            return 0;
        } catch (Exception ex) {
            await output.WriteLineAsync("CN100_CHECK " + JsonSerializer.Serialize(new { ok = false, message = ex.Message }));
            return 1;
        }
    }

    internal static async Task<int> RunBrokerAsync(string directory)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar)) ?? throw new InvalidDataException("客户端路径无效。");
        var paths = new RemoteLaunchPaths(root);
        if (!string.Equals(paths.Client, Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            return 1;
        paths.Validate();
        return await RemoteMultiplexBroker.RunAsync(paths.Client, paths.Bridge);
    }

    internal static async Task<int> RunAsync(string root)
    {
        bool announced = false;
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        async Task Report(bool ok, string message, int pid = 0) => await output.WriteLineAsync("CN100_RESULT " + JsonSerializer.Serialize(new { ok, message, pid }));
        try
        {
            using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true));
            using var readDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var buffer = new char[4097]; int length = 0;
            while (length < buffer.Length && await input.ReadAsync(buffer.AsMemory(length, 1), readDeadline.Token) > 0)
            { if (buffer[length] == '\n') break; length++; }
            if (length is 0 or > 4096) throw new InvalidDataException("远程启动请求无效。");
            using var json = JsonDocument.Parse(new string(buffer, 0, length));
            Array.Clear(buffer);
            string account = json.RootElement.GetProperty("account").GetString() ?? "";
            string password = json.RootElement.GetProperty("password").GetString() ?? "";
            GameAdapter.ValidateCredentials(account, password);
            var paths = new RemoteLaunchPaths(root);
            paths.Validate();
            var endpoint = ConnectionSettingsStore.ParseConnection(File.ReadAllBytes(paths.Endpoint));
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            string run = PathPolicy.Resolve(paths.Root, ".doflauncher", true);
            Directory.CreateDirectory(run);
            using var gate = File.Open(PathPolicy.Resolve(run, "pure-remote-start.lock", true), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (GameAdapter.IsGameRunning(root)) throw new InvalidOperationException("请先退出当前客户端及桥接组件。");

            var version = FileVersionInfo.GetVersionInfo(paths.Game);
            bool compatible = (version.FileMajorPart, version.FileMinorPart, version.FileBuildPart, version.FilePrivatePart) == (38, 9, 12, 0);
            await output.WriteLineAsync("CN100_STAGE resources");
            foreach (string folder in new[] { "ImagePacks2", "SoundPacks" })
            {
                var result = ResourceIndex.Prepare(paths.Client, folder, compatible);
                await output.WriteLineAsync($"CN100_CACHE {folder} {result}");
            }

            // The server may enforce its own policy; this host never compares or fabricates a PVF identity.
            await output.WriteLineAsync("CN100_STAGE login");
            var session = await RemoteLoginClient.LoginAsync(endpoint, account, password, deadline.Token);
            try
            {
                await output.WriteLineAsync("CN100_STAGE bridge");
                using var bridge = new LocalGameBridge(paths.Bridge, paths.BridgeDirectory, paths.Client);
                int bridgePid = bridge.ProcessId;
                await using var broker = await LaunchPreparation.ReadyAsync(bridge.ReadyAsync,
                    ct => RemoteBrokerClient.RegisterAsync(paths.Client, endpoint, session, bridgePid, paths.Game, ct),
                    deadline.Token);
                await output.WriteLineAsync("CN100_STAGE client");
                if (!await bridge.LaunchAsync(account, paths.Client, deadline.Token)) throw new IOException("本机组件未接受游戏启动请求。");
                using var game = await WaitForGameAsync(bridge, paths.Game, deadline.Token);
                await Report(true, "游戏进程已启动，正在加载客户端资源并连接服务器。",game.Id);
                announced = true;
                gate.Dispose();
                await game.WaitForExitAsync();
            }
            finally
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await RemoteLoginClient.LogoutAsync(endpoint, session.Ticket, stop.Token); }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or AuthenticationException) { }
            }
            return 0;
        }
        catch (Exception ex)
        {
            if (!announced) await Report(false, ex is IOException or InvalidDataException or InvalidOperationException or AuthenticationException or UnauthorizedAccessException
                ? ex.Message : ex is OperationCanceledException ? "远程启动超时，请检查服务器与客户端。" : "远程启动未完成，请检查本机桥接组件。");
            return 1;
        }
    }

    static async Task<Process> WaitForGameAsync(LocalGameBridge bridge, string path, CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (bridge.LaunchedGamePid is int pid)
            {
                using var identity = RemoteProcessIdentity.Open(pid, path);
                if (!identity.Alive) throw new IOException("游戏启动后退出。");
                var process = Process.GetProcessById(pid);
                try
                {
                    process.Refresh();
                    if (!process.HasExited && (process.MainWindowHandle != IntPtr.Zero || timer.Elapsed >= TimeSpan.FromSeconds(45))) return process;
                }
                catch { process.Dispose(); throw; }
                process.Dispose();
            }
            if (timer.Elapsed >= TimeSpan.FromSeconds(45)) throw new IOException("未观察到本次启动的游戏进程。");
            await Task.Delay(250, ct);
        }
    }
}
