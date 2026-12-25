using CN100.Transport;
using DOFLauncher.Core;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DOFLauncher;

public static class ConnectionSettingsStore
{
    public static string NormalizeInstallRoot(string directory, string baseDirectory)
    {
        string root = Path.GetFullPath(directory, baseDirectory);
        if (File.Exists(Path.Combine(root, "客户端", "DNF.exe"))) return root;
        string? parent = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar));
        if (File.Exists(Path.Combine(root, "DNF.exe")) && parent != null &&
            string.Equals(Path.GetFullPath(Path.Combine(parent, "客户端")), root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return parent;
        throw new InvalidDataException("请选择完整100CN根目录，或其中包含DNF.exe的“客户端”文件夹。");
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
        string path = PathPolicy.Resolve(root, settings.EndpointPath, true);
        byte[]? before = File.Exists(path) ? File.ReadAllBytes(path) : null;
        bool written = false;
        try
        {
            if (endpoint != null)
            {
                // Preserve unknown existing fields, but only import the four public endpoint fields.
                JsonObject node = before == null ? new() : JsonNode.Parse(before)?.AsObject() ?? throw new InvalidDataException("原连接配置无效。");
                foreach (var p in JsonSerializer.SerializeToNode(endpoint, RemoteProtocol.Json)!.AsObject())
                {
                    string key = node.Select(x => x.Key).FirstOrDefault(x => x.Equals(p.Key, StringComparison.OrdinalIgnoreCase)) ?? p.Key;
                    node[key] = p.Value?.DeepClone();
                }
                JsonFiles.Write(path, node); written = true;
            }
            JsonFiles.Write(settingsFile, settings);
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
