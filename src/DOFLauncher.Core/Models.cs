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
    public string ManifestUrl { get; init; } = "";
    public string UpdatePublicKeyPem { get; init; } = "";
    public string CommunityUrl { get; init; } = "";
    public string HostPath { get; init; } = "服务端/100CN典藏启动器/100CN启动器.exe";
    public string GamePath { get; init; } = "客户端/DNF.exe";
    public string PvfPath { get; init; } = "客户端/Script.pvf";
    public string EndpointPath { get; init; } = "客户端/remote100.json";
    public bool DevelopmentLoopbackHttp { get; init; }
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
public sealed record InstalledState(long Release = 0, string Version = "未登记", string ManifestSha256 = "", string[]? ManagedFiles = null);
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
