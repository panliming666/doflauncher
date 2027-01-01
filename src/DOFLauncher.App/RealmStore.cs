using CN100.Transport;
using DOFLauncher.Core;

namespace DOFLauncher;

// One shared client. Only an explicit realm change exchanges whole, verified files.
// Keep this independent of the signed updater and of the remote child process.
internal sealed class RealmStore(string root, LauncherSettings settings, Func<bool> running)
{
    internal sealed record Active(RemoteEndpoint Growth, string OriginalHash, byte[]? OriginalConnection);
    internal sealed record Journal(Active? Previous, string Hash, byte[]? Connection);
    string FileAt(string name) => PathPolicy.Resolve(root, ".doflauncher/realms/" + name, true);
    string Pvf => PathPolicy.Resolve(root, settings.PvfPath);
    string Connection => PathPolicy.Resolve(root, settings.EndpointPath, true);
    string Cache(string hash)
    {
        if (!RemoteProtocol.IsSha256(hash)) throw new InvalidDataException("区服资源摘要无效。");
        return FileAt(hash.ToLowerInvariant() + ".pvf");
    }

    internal bool Pending => File.Exists(FileAt("pending.json"));
    internal bool Configured => File.Exists(FileAt("growth.json"));
    internal bool IsGrowth => File.Exists(FileAt("active.json"));
    Active? Current => IsGrowth ? JsonFiles.Read<Active>(FileAt("active.json")) : null;

    static bool Same(string a, string b) => StringComparer.OrdinalIgnoreCase.Equals(a, b);
    internal static bool Matches(RemoteEndpoint a, RemoteEndpoint b) =>
        Same(a.Host,b.Host) && a.Port == b.Port && Same(a.CertificateSha256,b.CertificateSha256) && Same(a.PvfSha256,b.PvfSha256);

    internal RemoteEndpoint? Selected()
    {
        if (Pending) throw new InvalidOperationException("上次切服中断，请先点击修复。");
        if (Current is not { } current) return null;
        current.Growth.Validate();
        if (!File.Exists(Connection) || !Matches(current.Growth, ReadConnection(Connection)))
            throw new InvalidDataException("成长服连接文件已变化，请切回 100 服后重新导入。");
        return current.Growth;
    }

    internal static RemoteEndpoint ReadConnection(string path)
    {
        if (new FileInfo(path).Length is 0 or > 65536) throw new InvalidDataException("连接文件大小无效。");
        return ConnectionSettingsStore.ParseConnection(File.ReadAllBytes(path));
    }

    void CheckIdle()
    {
        if (!Same(settings.PvfPath,"客户端/Script.pvf") || !Same(settings.EndpointPath,"客户端/remote100.json"))
            throw new InvalidOperationException("切服需要标准 100CN 客户端路径。");
        if (running()) throw new InvalidOperationException("请退出当前游戏后再切换区服。");
        if (File.Exists(PathPolicy.Resolve(root, ".doflauncher/transaction.json", true)))
            throw new InvalidOperationException("请先修复未完成的客户端更新。");
    }

    static async Task Verify(string path, string expected, CancellationToken ct)
    {
        if (!File.Exists(path) || !Same(await Signatures.HashFileAsync(path, ct), expected))
            throw new InvalidDataException("PVF 文件缺失或与区服摘要不符，请检查配套文件。");
    }

    // Never write through a pre-existing staging file or modify the supplied source.
    static async Task CopyVerified(string source, string destination, string hash, CancellationToken ct)
    {
        string tmp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, true))
            await using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1048576, true))
            {
                await input.CopyToAsync(output, ct);
                output.Flush(true);
            }
            await Verify(tmp, hash, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(tmp, destination, true);
        }
        finally { File.Delete(tmp); }
    }

    internal async Task ImportAsync(RemoteEndpoint endpoint, string source, CancellationToken ct)
    {
        using var lease = ConnectionSettingsStore.AcquireConnectionLock(root);
        CheckIdle();
        if (Pending || IsGrowth) throw new InvalidOperationException("请先修复并切回 100 服，再导入成长服。");
        endpoint.Validate();
        var original = ConnectionSettingsStore.ResolveEndpoint(settings, root)
            ?? throw new InvalidOperationException("请先设置 100 服连接资料。");
        if (Same(endpoint.Host, original.Host) && endpoint.Port == original.Port)
            throw new InvalidDataException("两个区服需要不同的服务器地址或端口。");
        if (Same(endpoint.PvfSha256, original.PvfSha256))
            throw new InvalidDataException("请选择成长服的连接文件与配套 PVF。");
        RemoteHost.RemoteLaunchPaths.RequireRegularFile(source);
        if (new FileInfo(source).Length == 0) throw new InvalidDataException("请选择有效的成长服 PVF。");
        await Verify(Pvf, original.PvfSha256, ct);
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt("growth.json"))!);
        await CopyVerified(source, Cache(endpoint.PvfSha256), endpoint.PvfSha256, ct);
        JsonFiles.Write(FileAt("growth.json"), endpoint);
    }

    void RestoreConnection(byte[]? data)
    {
        if (data == null) { File.Delete(Connection); return; }
        string tmp = FileAt("connection-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(data);
                output.Flush(true);
            }
            File.Move(tmp, Connection, true);
        }
        finally { File.Delete(tmp); }
    }

    void SetActive(Active? active)
    {
        if (active == null) File.Delete(FileAt("active.json"));
        else JsonFiles.Write(FileAt("active.json"), active);
    }

    async Task RestoreAsync()
    {
        var entry = JsonFiles.Read<Journal>(FileAt("pending.json"));
        if (!File.Exists(Pvf) || !Same(await Signatures.HashFileAsync(Pvf), entry.Hash))
            await CopyVerified(Cache(entry.Hash), Pvf, entry.Hash, CancellationToken.None);
        bool sameConnection = entry.Connection == null ? !File.Exists(Connection) :
            File.Exists(Connection) && File.ReadAllBytes(Connection).AsSpan().SequenceEqual(entry.Connection);
        if (!sameConnection) RestoreConnection(entry.Connection);
        SetActive(entry.Previous);
        File.Delete(FileAt("pending.json"));
    }

    internal async Task RecoverAsync()
    {
        using var lease = ConnectionSettingsStore.AcquireConnectionLock(root);
        if (!Pending) return;
        CheckIdle();
        await RestoreAsync();
    }

    internal async Task SwitchAsync(bool growth, CancellationToken ct)
    {
        using var lease = ConnectionSettingsStore.AcquireConnectionLock(root);
        CheckIdle();
        if (Pending) throw new InvalidOperationException("请先修复上次中断的切换。");
        var previous = Current;
        if (growth == (previous != null)) return;
        var original = previous == null ? ConnectionSettingsStore.ResolveEndpoint(settings, root)
            ?? throw new InvalidOperationException("缺少 100 服连接资料。") : null;
        var alternate = previous?.Growth ?? ReadConnection(FileAt("growth.json"));
        alternate.Validate();
        if (original != null && Same(original.Host, alternate.Host) && original.Port == alternate.Port)
            throw new InvalidDataException("区服地址冲突，请重新导入连接文件。");
        if (original != null && Same(original.PvfSha256, alternate.PvfSha256))
            throw new InvalidDataException("区服资源相同，请检查正式服和成长服配置。");
        // A damaged growth file must not trap the player in the secondary realm.
        // Preserve unexpected bytes under their actual digest for rollback, but never
        // treat them as a valid growth package or alter the official snapshot.
        string oldHash = await Signatures.HashFileAsync(Pvf, ct);
        if (original != null && !Same(oldHash, original.PvfSha256))
            throw new InvalidDataException("当前 PVF 与 100 正式服不符，请检查原客户端。");
        string newHash = previous?.OriginalHash ?? alternate.PvfSha256;
        // Preserve a verified copy before the first exchange, and repair an invalid cache
        // only from a verified live file. Both snapshots survive an interrupted exchange.
        if (!File.Exists(Cache(oldHash)) || !Same(await Signatures.HashFileAsync(Cache(oldHash),ct),oldHash))
            await CopyVerified(Pvf, Cache(oldHash), oldHash, ct);
        if (File.Exists(Connection) && new FileInfo(Connection).Length > 65536)
            throw new InvalidDataException("区服连接文件过大。");
        byte[]? before = File.Exists(Connection) ? File.ReadAllBytes(Connection) : null;
        var stage = FileAt("next.pvf");
        try
        {
            await CopyVerified(Cache(newHash), stage, newHash, ct);
            ct.ThrowIfCancellationRequested();
            CheckIdle();
            JsonFiles.Write(FileAt("pending.json"), new Journal(previous, oldHash, before));
            try
            {
                File.Move(stage, Pvf, true);
                if (previous == null) RestoreConnection(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(alternate, RemoteProtocol.Json));
                else RestoreConnection(previous.OriginalConnection);
                SetActive(previous == null ? new Active(alternate, oldHash, before) : null);
                File.Delete(FileAt("pending.json"));
            }
            catch (Exception failure)
            {
                await RestoreAsync();
                throw new InvalidOperationException("区服切换未完成，已还原。请检查文件占用和磁盘空间。", failure);
            }
        }
        finally { File.Delete(stage); }
    }
}
