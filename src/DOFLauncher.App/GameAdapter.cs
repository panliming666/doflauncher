using CN100.Transport;
using DOFLauncher.Core;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DOFLauncher;
public sealed class GameAdapter(LauncherSettings settings, string root, string? testHostExecutable = null, RemoteEndpoint? growth = null)
{
    public static bool HasBridge(string root) => File.Exists(PathPolicy.Resolve(PortableAccess.ComponentRoot(AppContext.BaseDirectory, root), "单机通信/DnfBridge.exe", true));
    public static bool IsGameRunning(string? installRoot = null)
    {
        foreach (string name in new[] { "DNF", "ARAD", "100CN启动器", "DnfBridge" })
            foreach (var p in Process.GetProcessesByName(name)) { using (p) {
                try {
                    if (p.HasExited) continue;
                    if (installRoot == null) return true;
                    string? executable = p.MainModule?.FileName;
                    if (executable == null || executable.StartsWith(Path.GetFullPath(installRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
                } catch (System.ComponentModel.Win32Exception) { return true; }
                  catch (InvalidOperationException) { /* exited while inspected */ }
            } }
        return false;
    }
    RealmStore Realms => new(root, settings, () => IsGameRunning(root));
    public RemoteEndpoint Endpoint()
    {
        var selected = Realms.Selected();
        if ((growth == null) != (selected == null) ||
            (growth != null && !RealmStore.Matches(growth, selected!)))
            throw new InvalidOperationException("区服已在其他窗口切换，请重新检查后再登录。");
        if (selected != null) return selected;
        return ConnectionSettingsStore.ResolveEndpoint(settings, root) ?? throw new InvalidOperationException("此发行包尚未预置服务器资料。维护者部署后预置一次即可，玩家不需要导入文件。");
    }
    // A paired install also verifies the selected realm before sending credentials.
    // Report the actual file identity required by the existing host/remote protocol; never substitute
    // the preset hash to make an incompatible file appear valid.
    async Task<RemoteEndpoint> CurrentClientEndpointAsync(CancellationToken ct)
    {
        var endpoint = Endpoint();
        string pvf = PathPolicy.Resolve(root, settings.PvfPath);
        if (!File.Exists(pvf)) throw new FileNotFoundException("未找到客户端 Script.pvf，请检查客户端是否完整。");
        string actual = await Signatures.HashFileAsync(pvf, ct);
        if ((growth != null || Realms.Configured) && !actual.Equals(endpoint.PvfSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("客户端 PVF 与所选区服不匹配，请检查后再登录。");
        endpoint.PvfSha256 = actual;
        return endpoint;
    }
    public async Task<string> RegisterAsync(string account, string password, CancellationToken ct)
    {
        ValidateCredentials(account, password);
        using var lease = ConnectionSettingsStore.AcquireConnectionLock(root);
        if (File.Exists(PathPolicy.Resolve(root, ".doflauncher/transaction.json", true)))
            throw new InvalidOperationException("请先修复上次未完成的更新。");
        var endpoint = await CurrentClientEndpointAsync(ct);
        using var connection = await RemoteTlsConnection.ConnectAsync(endpoint, ct);
        await RemoteProtocol.WriteAsync(connection.Stream, new RemoteRequest { Action = "register", Account = account, Password = password, PvfSha256 = endpoint.PvfSha256 }, ct);
        var reply = await RemoteProtocol.ReadAsync<RemoteReply>(connection.Stream, ct);
        if (!reply.Ok) throw new InvalidDataException(reply.Message);
        return reply.Message;
    }
    public static void ValidateCredentials(string account, string password)
    {
        if (!RemoteProtocol.ValidAccount(account) || account.Length < 3 || password.Length is < 6 or > 64) throw new InvalidDataException("账号需3—30位小写字母、数字或 _.-，密码需6—64位。");
    }
    public async Task<string> LaunchAsync(string account, string password, CancellationToken ct, Action<string>? progress = null, Action<int>? onStarted = null)
    {
        ValidateCredentials(account, password);
        string host = testHostExecutable ?? Environment.ProcessPath ?? throw new IOException("无法定位当前登录器。");
        string game = PathPolicy.Resolve(root, settings.GamePath);
        if (!File.Exists(host) || !File.Exists(game) || (testHostExecutable == null && !HasBridge(root))) throw new FileNotFoundException("未找到完整客户端，请在设置中选择100CN客户端根目录。");
        progress?.Invoke("检查组件和游戏文件");
        if (testHostExecutable == null) new RemoteHost.RemoteLaunchPaths(root).Validate(requireEndpoint:false);
        if (IsGameRunning(root)) throw new InvalidOperationException("当前客户端已在运行。");
        using var lease = ConnectionSettingsStore.AcquireConnectionLock(root);
        if (File.Exists(PathPolicy.Resolve(root, ".doflauncher/transaction.json", true))) throw new InvalidOperationException("请先修复上次未完成的更新。");
        progress?.Invoke("校验当前客户端资源");
        var endpoint = await CurrentClientEndpointAsync(ct);
        if (IsGameRunning(root)) throw new InvalidOperationException("游戏或启动组件已在运行，请返回游戏窗口。");
        if (growth == null) ConnectionSettingsStore.WriteEndpoint(root, settings, endpoint);
        var start = new ProcessStartInfo(host) { WorkingDirectory = Path.GetDirectoryName(host)!, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8 };
        start.ArgumentList.Add("--pure-remote-stdio"); start.ArgumentList.Add("--root"); start.ArgumentList.Add(Path.GetFullPath(root)); start.Environment.Remove("CN100_MYSQL_CONNECTION");
        ct.ThrowIfCancellationRequested();
        progress?.Invoke("启动本机运行组件");
        using var process = Process.Start(start) ?? throw new IOException("无法启动100CN组件。");
        _ = process.StandardError.ReadToEndAsync(ct);
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { account, password })); process.StandardInput.Close();
        while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
        {
            if (!line.StartsWith("CN100_RESULT ", StringComparison.Ordinal))
            {
                string? status = line switch
                {
                    "CN100_STAGE resources" => "检查图包和音效索引，首次启动会生成缓存",
                    "CN100_STAGE login" => "连接服务器并验证账号",
                    "CN100_STAGE bridge" => "准备游戏组件和频道转发",
                    "CN100_STAGE forward" => "连接频道转发服务",
                    "CN100_STAGE client" => "等待游戏窗口",
                    _ => null
                };
                if (status != null) progress?.Invoke(status);
                continue;
            }
            using var reply = JsonDocument.Parse(line[13..]); string message = reply.RootElement.GetProperty("message").GetString() ?? "";
            if (!reply.RootElement.GetProperty("ok").GetBoolean()) throw new InvalidOperationException(message);
            if (reply.RootElement.TryGetProperty("pid",out var id) && id.TryGetInt32(out int pid) && pid>0)
                onStarted?.Invoke(pid);
            return message;
        }
        throw new IOException("启动组件提前退出，请检查客户端与服务器的配套版本。");
    }
}
