using System.Text.Json;

namespace DOFLauncher.Core;

public static class JsonFiles
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Options) ?? throw new InvalidDataException("配置文件为空。");
    public static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + ".new";
        using (var f = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None)) { f.Write(JsonSerializer.SerializeToUtf8Bytes(value, Options)); f.Flush(true); }
        File.Move(temp, path, true);
    }
}

public sealed record LauncherSettings
{
    public string Title { get; init; } = "阿拉德 · DOF";
    public string Channel { get; init; } = "100cn-stable";
    public string InstallDirectory { get; init; } = ".";
    public string ServerHost { get; init; } = "";
    public ServerConnectionPreset? ServerPreset { get; init; }
    public string ManifestUrl { get; init; } = "";
    public string UpdatePublicKeyPem { get; init; } = "";
    public string CommunityUrl { get; init; } = "";
    public string HostPath { get; init; } = ""; // Legacy configuration only.
    public string GamePath { get; init; } = "客户端/DNF.exe";
    public string PvfPath { get; init; } = "客户端/Script.pvf";
    public string EndpointPath { get; init; } = "客户端/remote100.json";
    public bool DevelopmentLoopbackHttp { get; init; }
}
public sealed record ServerConnectionPreset
{
    public int Port { get; init; } = 18443;
    public string CertificateSha256 { get; init; } = "";
    public string PvfSha256 { get; init; } = "";

    public void Validate()
    {
        static bool Hash(string s) => s.Length == 64 && s.All(Uri.IsHexDigit);
        if (Port is < 1 or > 65535 || !Hash(CertificateSha256) || !Hash(PvfSha256))
            throw new InvalidDataException("发行包的服务器预置资料不完整，请使用维护者提供的配套发行包。");
    }
    public static ServerConnectionPreset FromConnection(byte[] bytes)
    {
        if (bytes.Length is 0 or > 65536) throw new InvalidDataException("公开连接配置大小无效。");
        using var doc = JsonDocument.Parse(bytes);
        var source = doc.RootElement;
        if (source.ValueKind != JsonValueKind.Object) throw new InvalidDataException("公开连接配置格式无效。");
        foreach (var p in source.EnumerateObject()) if (p.Name.Equals("endpoint", StringComparison.OrdinalIgnoreCase)) { source = p.Value; break; }
        var preset = JsonSerializer.Deserialize<ServerConnectionPreset>(source.GetRawText(), JsonFiles.Options) ?? throw new InvalidDataException("公开连接配置为空。");
        preset.Validate(); return preset;
    }
}
public sealed record ReleaseFile(string Path, long Size, string Sha256);
public sealed record ReleaseManifest
{
    public int Schema { get; init; } = 1;
    public string Channel { get; init; } = "100cn-stable";
    public long Release { get; init; }
    public string Version { get; init; } = "";
    public string Headline { get; init; } = "新的冒险，现已开启";
    public string[] Notes { get; init; } = [];
    public string PvfSha256 { get; init; } = "";
    public List<ReleaseFile> Files { get; init; } = [];
    public List<string> DeletedFiles { get; init; } = [];
}
public sealed record InstalledState(long Release = 0, string Version = "未登记", string ManifestSha256 = "", string[]? ManagedFiles = null, string PvfSha256 = "");
public sealed record FileStamp(string Path, long Size, long WriteTicks, string Sha256);
public sealed record UpdateProgress(string Phase, string Detail, long Completed = 0, long Total = 0)
{
    public double Percent => Total > 0 ? Math.Clamp(Completed * 100.0 / Total, 0, 100) : 0;
}
public sealed record UpdatePlan(ReleaseManifest Manifest, string ManifestHash, List<ReleaseFile> Changed, List<string> Deleted)
{
    public long DownloadBytes => Changed.Sum(x => x.Size);
    public bool HasChanges => Changed.Count > 0 || Deleted.Count > 0;
}
