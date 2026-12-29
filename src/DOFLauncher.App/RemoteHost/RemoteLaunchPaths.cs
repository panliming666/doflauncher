using System.Text.Json.Nodes;
using DOFLauncher.Core;

namespace DOFLauncher.RemoteHost;

// Remote-only path. It does not initialize the original single-player runtime, repair
// resources, load a MOD manifest, or write Script.pvf. Only the paired bridge is launched.
internal sealed class RemoteLaunchPaths
{
    internal string Root { get; }
    internal string Client { get; }
    internal string ComponentRoot { get; }
    internal bool UsesBundledBridge { get; }
    internal string BridgeDirectory { get; }
    internal string Bridge { get; }
    internal string Game { get; }
    internal string Endpoint { get; }

    internal RemoteLaunchPaths(string root, string? packageRoot = null)
    {
        Root = Path.GetFullPath(root);
        Client = PathPolicy.Resolve(Root, "客户端", true);
        string? bundle = PortableAccess.BundledRoot(packageRoot ?? AppContext.BaseDirectory);
        UsesBundledBridge = bundle != null;
        ComponentRoot = bundle ?? PathPolicy.Resolve(Root, "服务端", true);
        BridgeDirectory = PathPolicy.Resolve(ComponentRoot, "单机通信", true);
        Bridge = PathPolicy.Resolve(ComponentRoot, "单机通信/DnfBridge.exe", true);
        Game = PathPolicy.Resolve(Root, "客户端/DNF.exe", true);
        Endpoint = PathPolicy.Resolve(Root, "客户端/remote100.json", true);
    }

    internal static void RequireRegularFile(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("缺少运行文件：" + Path.GetFileName(path));
        for (string? current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("运行文件路径存在链接，请选择实际目录。");
    }

    internal void Validate(bool requireEndpoint = true)
    {
        string config = Path.Combine(BridgeDirectory, "Config", "launcher.json");
        if (requireEndpoint) RequireRegularFile(Endpoint);
        foreach (string path in new[] { Game, Bridge, Path.Combine(BridgeDirectory,"coreclr.dll"), Path.ChangeExtension(Bridge, ".dll"),
            Path.Combine(BridgeDirectory, "DnfBridge.deps.json"), Path.Combine(BridgeDirectory, "DnfBridge.runtimeconfig.json"),
            config, Path.Combine(Client, "Script.pvf"), Path.Combine(Client, "100Plugins", "100CN.dll"), Path.Combine(Client, "100Plugins", "100CNPlugins.dll"),
            Path.Combine(Client, "100Plugins", "us100_client.dll") }) RequireRegularFile(path);
        var node = JsonNode.Parse(File.ReadAllText(config));
        if (node?["mode"]?.GetValue<string>() != "online" ||
            !ValidClientSetting(node["clientDirectory"]?.GetValue<string>()) ||
            node["serverAddress"]?.GetValue<string>() != "127.0.0.1:7001" ||
            node["server"]?["host"]?.GetValue<string>() != "127.0.0.1" || node["server"]?["port"]?.GetValue<int>() != 7001)
            throw new InvalidDataException("DnfBridge 配置未指向配套客户端与本机连接转发端口。");
    }

    // DnfBridge receives the selected absolute clientDir in its launch request.
    // Accept the unchanged factory default only in the launcher's own bundle.
    // A legacy per-game bridge still has to match its exact client.
    bool ValidClientSetting(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        string normalized = value.Replace('/', Path.DirectorySeparatorChar);
        if (UsesBundledBridge && normalized == Path.Combine("..","..","客户端")) return true;
        return Path.GetFullPath(normalized, BridgeDirectory).Equals(Client, StringComparison.OrdinalIgnoreCase);
    }
}
