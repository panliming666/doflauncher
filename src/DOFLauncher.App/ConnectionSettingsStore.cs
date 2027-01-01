using CN100.Transport;
using DOFLauncher.Core;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DOFLauncher;

public static class ConnectionSettingsStore
{
    public static RemoteEndpoint? ResolveEndpoint(LauncherSettings settings, string root, string? selectedHost = null)
    {
        string path = PathPolicy.Resolve(root, settings.EndpointPath, true);
        RemoteEndpoint? existing = File.Exists(path) ? ParseConnection(File.ReadAllBytes(path)) : null;
        ServerConnectionPreset? preset = settings.ServerPreset;
        if (preset == null && existing != null)
            preset = new() { Port = existing.Port, CertificateSha256 = existing.CertificateSha256, PvfSha256 = existing.PvfSha256 };
        if (preset == null) return null;
        preset.Validate();
        string host = (selectedHost ?? (settings.ServerHost.Length > 0 ? settings.ServerHost : existing?.Host) ?? "").Trim();
        if (host.Length == 0) throw new InvalidDataException("请先在设置中填写服务器IP。");
        // A verified resource update may have advanced the generated endpoint's PVF.
        string pvf = existing != null && existing.Port == preset.Port && existing.CertificateSha256.Equals(preset.CertificateSha256, StringComparison.OrdinalIgnoreCase)
            ? existing.PvfSha256 : preset.PvfSha256;
        string statePath = PathPolicy.Resolve(root, ".doflauncher/state.json", true);
        if (File.Exists(statePath))
        {
            var state = JsonFiles.Read<InstalledState>(statePath);
            if (state.PvfSha256.Length == 64 && state.PvfSha256.All(Uri.IsHexDigit) && (state.ManagedFiles ?? []).Contains(settings.PvfPath, StringComparer.OrdinalIgnoreCase))
                pvf = state.PvfSha256;
        }
        var result = new RemoteEndpoint { Host = host, Port = preset.Port, CertificateSha256 = preset.CertificateSha256, PvfSha256 = pvf };
        result.Validate(); return result;
    }

    public static LauncherSettings SavePlayerSettings(string settingsFile, LauncherSettings settings, Func<bool> gameRunning)
    {
        if (Uri.CheckHostName(settings.ServerHost.Trim()) == UriHostNameType.Unknown) throw new InvalidDataException("请填写有效的服务器IP或域名。");
        string root = NormalizeInstallRoot(settings.InstallDirectory, Path.GetDirectoryName(Path.GetFullPath(settingsFile))!);
        var endpoint = ResolveEndpoint(settings, root);
        var preset = settings.ServerPreset ?? (endpoint == null ? null : new ServerConnectionPreset { Port = endpoint.Port, CertificateSha256 = endpoint.CertificateSha256, PvfSha256 = endpoint.PvfSha256 });
        var saved = settings with { InstallDirectory = root, ServerHost = settings.ServerHost.Trim(), ServerPreset = preset };
        Save(settingsFile, saved, endpoint, gameRunning);
        return saved;
    }

    public static IDisposable AcquireConnectionLock(string root)
    {
        Directory.CreateDirectory(PathPolicy.Resolve(root, ".doflauncher", true));
        return new FileStream(PathPolicy.Resolve(root, ".doflauncher/update.lock", true), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public static void WriteEndpoint(string root, LauncherSettings settings, RemoteEndpoint endpoint)
    {
        endpoint.Validate(); string path = PathPolicy.Resolve(root, settings.EndpointPath, true);
        JsonObject node = File.Exists(path) ? JsonNode.Parse(File.ReadAllBytes(path))?.AsObject() ?? throw new InvalidDataException("原连接配置无效。") : new();
        bool changed = !File.Exists(path);
        foreach (var p in JsonSerializer.SerializeToNode(endpoint, RemoteProtocol.Json)!.AsObject())
        {
            string key = node.Select(x => x.Key).FirstOrDefault(x => x.Equals(p.Key, StringComparison.OrdinalIgnoreCase)) ?? p.Key;
            if (!JsonNode.DeepEquals(node[key], p.Value)) changed = true;
            node[key] = p.Value?.DeepClone();
        }
        if (changed) JsonFiles.Write(path, node);
    }

    public static string NormalizeInstallRoot(string directory, string baseDirectory)
    {
        string root = PortableAccess.ResolveInstallDirectory(directory, baseDirectory);
        if (File.Exists(root))
        {
            if (!Path.GetFileName(root).Equals("DNF.exe", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请选择配套客户端的 DNF.exe。");
            root = Path.GetDirectoryName(root)!;
        }
        if (File.Exists(Path.Combine(root, "客户端", "DNF.exe"))) return root;
        string? parent = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar));
        if (File.Exists(Path.Combine(root, "DNF.exe")) && parent != null &&
            string.Equals(Path.GetFullPath(Path.Combine(parent, "客户端")), root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return parent;
        throw new InvalidDataException("请选择配套100CN的“客户端”文件夹中的 DNF.exe，或完整100CN根目录。");
    }

    public static RemoteEndpoint ParseConnection(byte[] bytes)
    {
        if (bytes.Length is 0 or > 65536) throw new InvalidDataException("连接文件大小无效。");
        using var doc = JsonDocument.Parse(bytes);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("连接文件格式无效。");
        var source = doc.RootElement;
        foreach (var p in doc.RootElement.EnumerateObject())
            if (p.Name.Equals("endpoint", StringComparison.OrdinalIgnoreCase)) { source = p.Value; break; }
        var endpoint = JsonSerializer.Deserialize<RemoteEndpoint>(source.GetRawText(), RemoteProtocol.Json) ?? throw new InvalidDataException("连接文件中没有服务器配置。");
        endpoint.Validate();
        return endpoint;
    }

    public static string ValidatePublicKey(string pem)
    {
        if (pem.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请导入发布公钥，不要导入私钥。");
        using var key = ECDsa.Create(); key.ImportFromPem(pem);
        if (key.KeySize != 256) throw new InvalidDataException("更新公钥必须使用P-256。");
        return key.ExportSubjectPublicKeyInfoPem();
    }

    public static void ValidateUpdateSettings(LauncherSettings settings)
    {
        if (settings.ManifestUrl.Length == 0) return;
        if (!Uri.TryCreate(settings.ManifestUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || url.Query.Length > 0 || url.Fragment.Length > 0 || url.UserInfo.Length > 0)
            throw new InvalidDataException("更新地址应是可直接访问的HTTPS清单文件地址，不是网盘分享页。");
        if (!url.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请填写发布清单文件地址，例如 https://下载站/100cn/manifest.json。");
        if (string.IsNullOrWhiteSpace(settings.UpdatePublicKeyPem)) throw new InvalidDataException("启用在线更新前，请导入维护者提供的更新公钥。");
        _ = ValidatePublicKey(settings.UpdatePublicKeyPem);
    }

    public static void Save(string settingsFile, LauncherSettings settings, RemoteEndpoint? endpoint, Func<bool> gameRunning)
    {
        string root = NormalizeInstallRoot(settings.InstallDirectory, Path.GetDirectoryName(Path.GetFullPath(settingsFile))!);
        settings = settings with { InstallDirectory = root, DevelopmentLoopbackHttp = false };
        ValidateUpdateSettings(settings); endpoint?.Validate();
        if (gameRunning()) throw new InvalidOperationException("请先退出此客户端的游戏，再更改连接配置。");
        string internalDirectory = PathPolicy.Resolve(root, ".doflauncher", true); Directory.CreateDirectory(internalDirectory);
        using var lease = new FileStream(PathPolicy.Resolve(root, ".doflauncher/update.lock", true), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (File.Exists(PathPolicy.Resolve(root, ".doflauncher/transaction.json", true))) throw new InvalidOperationException("请先修复上次未完成的更新，再更改设置。");
        var realms = new RealmStore(root, settings, gameRunning);
        if (realms.Pending || realms.IsGrowth)
            throw new InvalidOperationException("请先恢复 100 服再保存基础设置。");
        PortableAccess.ValidateBundle(Path.GetDirectoryName(Path.GetFullPath(settingsFile))!, root);
        string path = PathPolicy.Resolve(root, settings.EndpointPath, true);
        byte[]? before = File.Exists(path) ? File.ReadAllBytes(path) : null;
        bool written = false;
        try
        {
            if (endpoint != null)
            {
                WriteEndpoint(root, settings, endpoint); written = true;
            }
            string baseDir = Path.GetDirectoryName(Path.GetFullPath(settingsFile))!;
            JsonFiles.Write(settingsFile, PortableAccess.IsAdjacent(baseDir, root)
                ? settings with { InstallDirectory = ".." } : settings);
        }
        catch
        {
            if (written)
            {
                if (before == null) File.Delete(path);
                else { string temp = path + ".restore"; File.WriteAllBytes(temp, before); File.Move(temp, path, true); }
            }
            throw;
        }
    }
}

