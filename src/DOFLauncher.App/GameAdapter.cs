using CN100.Transport;
using DOFLauncher.Core;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DOFLauncher;
public sealed class GameAdapter(LauncherSettings settings, string root, string? testHostExecutable = null)
{
    public static bool HasBridge(string root) => File.Exists(PathPolicy.Resolve(root, "服务端/单机通信/DnfBridge.exe", true));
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
    public RemoteEndpoint Endpoint()
    {
        return ConnectionSettingsStore.ResolveEndpoint(settings, root) ?? throw new InvalidOperationException("此发行包尚未预置服务器资料。维护者部署后预置一次即可，玩家不需要导入文件。");
    }
    // The server, not this player-side launcher, decides whether the current PVF is compatible.
    // Report the actual file identity required by the existing host/remote protocol; never substitute
    // the preset hash to make an incompatible file appear valid.
    async Task<RemoteEndpoint> CurrentClientEndpointAsync(CancellationToken ct)
    {
        var endpoint = Endpoint();
        string pvf = PathPolicy.Resolve(root, settings.PvfPath);
        if (!File.Exists(pvf)) throw new FileNotFoundException("未找到客户端 Script.pvf，请检查客户端是否完整。");
        endpoint.PvfSha256 = await Signatures.HashFileAsync(pvf, ct);
        return endpoint;
    }
    public async Task<string> RegisterAsync(string account, string password, CancellationToken ct)
    {
        ValidateCredentials(account, password); var endpoint = await CurrentClientEndpointAsync(ct);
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
    public async Task<string> LaunchAsync(string account, string password, CancellationToken ct)
    {
        ValidateCredentials(account, password);
        string host = testHostExecutable ?? Environment.ProcessPath ?? throw new IOException("无法定位当前登录器。");
        string game = PathPolicy.Resolve(root, settings.GamePath);
        if (!File.Exists(host) || !File.Exists(game) || (testHostExecutable == null && !HasBridge(root))) throw new FileNotFoundException("未找到完整客户端，请在设置中选择100CN客户端根目录。");
        using var lease = ConnectionSettingsStore.AcquireConnectionLock(root);
        if (File.Exists(PathPolicy.Resolve(root, ".doflauncher/transaction.json", true))) throw new InvalidOperationException("请先修复上次未完成的更新。");
        var endpoint = await CurrentClientEndpointAsync(ct);
        if (IsGameRunning(root)) throw new InvalidOperationException("游戏或启动组件已在运行，请返回游戏窗口。");
        ConnectionSettingsStore.WriteEndpoint(root, settings, endpoint);
        var start = new ProcessStartInfo(host) { WorkingDirectory = Path.GetDirectoryName(host)!, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false) };
        start.ArgumentList.Add("--pure-remote-stdio"); start.ArgumentList.Add("--root"); start.ArgumentList.Add(Path.GetFullPath(root)); start.Environment.Remove("CN100_MYSQL_CONNECTION");
        using var process = Process.Start(start) ?? throw new IOException("无法启动100CN组件。");
        _ = process.StandardError.ReadToEndAsync(ct);
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { account, password })); process.StandardInput.Close();
        while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
        {
            if (!line.StartsWith("CN100_RESULT ", StringComparison.Ordinal)) continue;
            using var reply = JsonDocument.Parse(line[13..]); string message = reply.RootElement.GetProperty("message").GetString() ?? "";
            if (!reply.RootElement.GetProperty("ok").GetBoolean()) throw new InvalidOperationException(message);
            return message;
        }
        throw new IOException("启动组件提前退出，请检查客户端与服务器的配套版本。");
    }
}
