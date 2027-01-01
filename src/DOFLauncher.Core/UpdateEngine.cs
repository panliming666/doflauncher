using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DOFLauncher.Core;

public sealed class UpdateEngine(HttpClient http, LauncherSettings settings, string root, Func<bool> gameRunning)
{
    const int ManifestLimit = 8 * 1024 * 1024;
    string Internal(string p) => PathPolicy.Resolve(root, ".doflauncher/" + p, true);
    public InstalledState State => File.Exists(Internal("state.json")) ? JsonFiles.Read<InstalledState>(Internal("state.json")) : new();
    public bool HasPendingRecovery => File.Exists(Internal("transaction.json"));
    public IDisposable AcquireInstallLock()
    {
        Directory.CreateDirectory(Internal("cache"));
        var lease = new FileStream(Internal("update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            if (File.Exists(Internal("realms/active.json")) || File.Exists(Internal("realms/pending.json")))
                throw new InvalidOperationException("请先恢复 100 服再更新客户端。");
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }
    public static HttpClient CreateHttpClient() => new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    static async Task<byte[]> ReadLimited(HttpResponseMessage response, int max, CancellationToken ct)
    {
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > max) throw new InvalidDataException("更新清单超过大小限制。");
        await using var input = await response.Content.ReadAsStreamAsync(ct); using var data = new MemoryStream();
        byte[] buffer = new byte[16384]; int n;
        while ((n = await input.ReadAsync(buffer, ct)) > 0) { if (data.Length + n > max) throw new InvalidDataException("更新响应过大。"); data.Write(buffer, 0, n); }
        return data.ToArray();
    }
    void ValidateUrl(Uri url)
    {
        if (!url.IsAbsoluteUri || url.UserInfo.Length > 0 || url.Fragment.Length > 0 || url.Query.Length > 0 ||
            (url.Scheme != Uri.UriSchemeHttps && !(settings.DevelopmentLoopbackHttp && url.Scheme == Uri.UriSchemeHttp && IPAddress.TryParse(url.Host, out var ip) && IPAddress.IsLoopback(ip))))
            throw new InvalidDataException("更新源必须使用HTTPS；测试HTTP仅限本机回环地址。");
    }
    void ValidateManifest(ReleaseManifest m)
    {
        if (m.Schema != 1 || m.Channel != settings.Channel || m.Release <= 0 || string.IsNullOrWhiteSpace(m.Version) || m.Files.Count is < 1 or > 50000 || m.DeletedFiles.Count > 50000)
            throw new InvalidDataException("更新清单版本或客户端渠道不匹配。");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in m.Files)
        {
            PathPolicy.Resolve(root, f.Path);
            if (!paths.Add(f.Path) || f.Size < 0 || f.Size > 64L * 1024 * 1024 * 1024 || f.Sha256.Length != 64 || !f.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("更新文件清单无效。");
        }
        if (m.Files.Sum(x => x.Size) > 512L * 1024 * 1024 * 1024) throw new InvalidDataException("更新内容超过容量限制。");
        foreach (var p in m.DeletedFiles)
        {
            PathPolicy.Resolve(root, p);
            if (!paths.Add(p)) throw new InvalidDataException("更新清单中有重复或冲突的路径。");
        }
        if (m.PvfSha256.Length > 0 && !m.Files.Any(f => f.Path.Equals(settings.PvfPath, StringComparison.OrdinalIgnoreCase) && f.Sha256.Equals(m.PvfSha256, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("更新清单的PVF身份不一致。");
    }
    public async Task<UpdatePlan> CheckAsync(IProgress<UpdateProgress>? progress = null, CancellationToken ct = default, bool forceVerify = false)
    {
        using var lease = AcquireInstallLock();
        if (HasPendingRecovery) throw new InvalidOperationException("上次更新尚未恢复，请先执行修复。");
        var url = new Uri(settings.ManifestUrl); ValidateUrl(url);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(40));
        progress?.Report(new("检查更新", "正在获取发布清单"));
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        byte[] payload = await ReadLimited(response, ManifestLimit, deadline.Token);
        using var sigResponse = await http.GetAsync(new Uri(url.AbsoluteUri + ".sig"), HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        byte[] sig = await ReadLimited(sigResponse, 1024, deadline.Token);
        Signatures.Verify(payload, sig, settings.UpdatePublicKeyPem);
        var manifest = JsonSerializer.Deserialize<ReleaseManifest>(payload, JsonFiles.Options) ?? throw new InvalidDataException("更新清单为空。");
        ValidateManifest(manifest);
        var state = State; string hash = Signatures.Hash(payload);
        if (manifest.Release < state.Release || (manifest.Release == state.Release && state.ManifestSha256.Length > 0 && hash != state.ManifestSha256))
            throw new InvalidDataException("服务器发布清单早于或不匹配已安装版本。");
        var changed = new List<ReleaseFile>();
        var stamps = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        if (!forceVerify && File.Exists(Internal("file-index.json")))
        {
            try { foreach (var s in JsonFiles.Read<List<FileStamp>>(Internal("file-index.json"))) stamps[s.Path] = s; }
            catch (Exception e) when (e is JsonException or InvalidDataException or IOException) { stamps.Clear(); }
        }
        var nextStamps = new List<FileStamp>();
        for (int i = 0; i < manifest.Files.Count; i++)
        {
            ct.ThrowIfCancellationRequested(); var f = manifest.Files[i]; string path = PathPolicy.Resolve(root, f.Path);
            progress?.Report(new("校验客户端", f.Path, i, manifest.Files.Count));
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != f.Size) { changed.Add(f); continue; }
            bool cached = stamps.TryGetValue(f.Path, out var stamp) && stamp.Size == info.Length && stamp.WriteTicks == info.LastWriteTimeUtc.Ticks && stamp.Sha256.Equals(f.Sha256, StringComparison.OrdinalIgnoreCase);
            if (!cached && !(await Signatures.HashFileAsync(path, ct)).Equals(f.Sha256, StringComparison.OrdinalIgnoreCase)) changed.Add(f);
            else nextStamps.Add(new(f.Path, info.Length, info.LastWriteTimeUtc.Ticks, f.Sha256));
        }
        JsonFiles.Write(Internal("file-index.json"), nextStamps);
        var current = manifest.Files.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = manifest.DeletedFiles.Concat((state.ManagedFiles ?? []).Where(x => !current.Contains(x))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (string p in removed) PathPolicy.Resolve(root, p);
        return new(manifest, hash, changed, removed.Where(p => File.Exists(PathPolicy.Resolve(root, p))).ToList());
    }
    string CachePath(ReleaseFile file) => Internal("cache/" + file.Sha256.ToLowerInvariant());
    async Task Download(ReleaseFile file, IProgress<UpdateProgress>? progress, long completed, long total, CancellationToken ct)
    {
        string cache = CachePath(file); string partial = cache + ".part";
        if (File.Exists(cache) && new FileInfo(cache).Length == file.Size && (await Signatures.HashFileAsync(cache, ct)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)) return;
        if (File.Exists(cache)) File.Delete(cache);
        long offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (offset > file.Size) { File.Delete(partial); offset = 0; }
        if (offset < file.Size)
        {
            var baseUrl = new Uri(new Uri(settings.ManifestUrl), ".");
            var uri = new Uri(baseUrl, "objects/" + file.Sha256.ToLowerInvariant()); ValidateUrl(uri);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
            using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct); headerTimeout.CancelAfter(TimeSpan.FromSeconds(40));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token); response.EnsureSuccessStatusCode();
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = response.Content.Headers.ContentRange;
                if (range?.From != offset || range.Length != file.Size) throw new InvalidDataException("下载续传范围不匹配。");
            }
            else if (response.StatusCode == HttpStatusCode.OK) offset = 0;
            else throw new InvalidDataException("下载服务器返回了不支持的响应。");
            await using var output = new FileStream(partial, offset == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.None, 1024 * 1024, FileOptions.Asynchronous);
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            byte[] buffer = new byte[256 * 1024];
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct); idle.CancelAfter(TimeSpan.FromSeconds(40));
                int n = await input.ReadAsync(buffer, idle.Token); if (n == 0) break;
                if (offset + n > file.Size) throw new InvalidDataException("下载内容超过发布声明的大小。");
                await output.WriteAsync(buffer.AsMemory(0, n), ct); offset += n;
                progress?.Report(new("下载更新", file.Path, completed + offset, total));
            }
            await output.FlushAsync(ct); output.Flush(true);
        }
        if (!File.Exists(partial) && file.Size == 0) File.WriteAllBytes(partial, []);
        if (!File.Exists(partial) || new FileInfo(partial).Length != file.Size) throw new IOException("下载尚未完整，下次可继续。");
        if (!(await Signatures.HashFileAsync(partial, ct)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)) { File.Delete(partial); throw new InvalidDataException("下载文件校验失败，已丢弃损坏内容。"); }
        File.Move(partial, cache, true);
    }
    public async Task ApplyAsync(UpdatePlan plan, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        using var lease = AcquireInstallLock();
        if (gameRunning()) throw new InvalidOperationException("请先退出游戏，再安装更新。");
        if (HasPendingRecovery) throw new InvalidOperationException("请先恢复上次未完成的更新。");
        ValidateManifest(plan.Manifest);
        var installed = State;
        if (plan.Manifest.Release < installed.Release || (plan.Manifest.Release == installed.Release && installed.ManifestSha256.Length > 0 && installed.ManifestSha256 != plan.ManifestHash))
            throw new InvalidDataException("客户端版本已变化，请重新检查更新。");
        long required = plan.DownloadBytes;
        foreach (var file in plan.Changed) { string p = PathPolicy.Resolve(root, file.Path); if (File.Exists(p)) required = checked(required + new FileInfo(p).Length); }
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!);
        if (drive.AvailableFreeSpace < required + 64L * 1024 * 1024) throw new IOException("磁盘剩余空间不足，未修改客户端。");
        long completed = 0;
        foreach (var f in plan.Changed) { await Download(f, progress, completed, plan.DownloadBytes, ct); completed += f.Size; }
        ct.ThrowIfCancellationRequested();
        if (gameRunning()) throw new InvalidOperationException("游戏正在运行，已保留下载文件，请退出游戏后重试。");
        string id = Guid.NewGuid().ToString("N"); string folder = Internal("backups/" + id); Directory.CreateDirectory(folder);
        var changes = new List<(string Path, string? Source, bool Internal)>();
        changes.AddRange(plan.Changed.Select(f => (f.Path, (string?)CachePath(f), false)));
        changes.AddRange(plan.Deleted.Select(p => (p, (string?)null, false)));
        string endpoint = PathPolicy.Resolve(root, settings.EndpointPath, true);
        if (plan.Manifest.PvfSha256.Length > 0 && File.Exists(endpoint))
        {
            var node = JsonNode.Parse(await File.ReadAllTextAsync(endpoint, ct))?.AsObject() ?? throw new InvalidDataException("服务器连接配置无效。");
            string key = node.Select(x => x.Key).FirstOrDefault(x => x.Equals("pvfSha256", StringComparison.OrdinalIgnoreCase)) ?? "pvfSha256";
            node[key] = plan.Manifest.PvfSha256;
            string staged = Internal("cache/endpoint-" + id + ".json"); await File.WriteAllTextAsync(staged, node.ToJsonString(JsonFiles.Options), ct);
            changes.Add((settings.EndpointPath, staged, true));
        }
        var next = new InstalledState(plan.Manifest.Release, plan.Manifest.Version, plan.ManifestHash, plan.Manifest.Files.Select(f => f.Path).ToArray(), plan.Manifest.PvfSha256);
        string stateStaged = Internal("cache/state-" + id + ".json"); JsonFiles.Write(stateStaged, next);
        changes.Add((".doflauncher/state.json", stateStaged, true));
        var journal = new UpdateJournal(id, []);
        for (int i = 0; i < changes.Count; i++)
        {
            var op = changes[i]; string dest = PathPolicy.Resolve(root, op.Path, op.Internal);
            bool existed = File.Exists(dest); string backup = "backups/" + id + "/" + i;
            string backupHash = "";
            if (existed)
            {
                using (var exclusive = new FileStream(dest, FileMode.Open, FileAccess.Read, FileShare.None))
                using (var b = new FileStream(Internal(backup), FileMode.CreateNew, FileAccess.Write, FileShare.None)) { exclusive.CopyTo(b); b.Flush(true); }
                backupHash = await Signatures.HashFileAsync(Internal(backup), ct);
            }
            journal.Operations.Add(new(op.Path, existed, backup, backupHash, op.Internal));
        }
        ct.ThrowIfCancellationRequested();
        JsonFiles.Write(Internal("transaction.json"), journal);
        try
        {
            // Once a transaction starts, cancellation is deferred until commit/rollback.
            for (int i = 0; i < changes.Count; i++)
            {
                var op = changes[i]; string dest = PathPolicy.Resolve(root, op.Path, op.Internal);
                progress?.Report(new("安装更新", op.Internal ? "正在保存客户端版本" : op.Path, i, changes.Count));
                if (op.Source == null) File.Delete(dest); else AtomicCopy(op.Source, dest);
            }
            foreach (var f in plan.Changed)
                if (!(await Signatures.HashFileAsync(PathPolicy.Resolve(root, f.Path))).Equals(f.Sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException("安装后校验失败。");
            File.Delete(Internal("transaction.json"));
            progress?.Report(new("更新完成", "客户端已就绪", 1, 1));
        }
        catch { Restore(journal); throw; }
    }
    static void AtomicCopy(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!); string temp = target + ".dof-update";
        try { File.Copy(source, temp, true); using (var f = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) f.Flush(true); File.Move(temp, target, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    void Restore(UpdateJournal journal)
    {
        if (!Guid.TryParseExact(journal.Id, "N", out _) || journal.Operations.Count > 100002) throw new InvalidDataException("更新恢复记录无效。");
        foreach (var op in journal.Operations)
        {
            if (!op.Backup.StartsWith("backups/" + journal.Id + "/", StringComparison.Ordinal) || (op.Internal && op.Path != ".doflauncher/state.json" && op.Path != settings.EndpointPath)) throw new InvalidDataException("恢复记录包含无效路径。");
            string dest = PathPolicy.Resolve(root, op.Path, op.Internal); string backup = Internal(op.Backup);
            if (op.Existed && (!File.Exists(backup) || !Signatures.HashFileAsync(backup).GetAwaiter().GetResult().Equals(op.BackupHash, StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("更新备份不完整，请保留当前目录联系维护者。");
            _ = dest;
        }
        foreach (var op in journal.Operations.AsEnumerable().Reverse())
        {
            string dest = PathPolicy.Resolve(root, op.Path, op.Internal);
            if (op.Existed) AtomicCopy(Internal(op.Backup), dest); else if (File.Exists(dest)) File.Delete(dest);
        }
        File.Delete(Internal("transaction.json"));
    }
    public void Recover()
    {
        using var lease = AcquireInstallLock();
        if (!HasPendingRecovery) return;
        if (gameRunning()) throw new InvalidOperationException("请退出游戏后修复上次更新。");
        Restore(JsonFiles.Read<UpdateJournal>(Internal("transaction.json")));
    }
}
public sealed record UpdateOperation(string Path, bool Existed, string Backup, string BackupHash, bool Internal = false);
public sealed record UpdateJournal(string Id, List<UpdateOperation> Operations);
