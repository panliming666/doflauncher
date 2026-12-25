using DOFLauncher.Core;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

Console.OutputEncoding = Encoding.UTF8;
try
{
    if (args.Length == 0) throw new ArgumentException("用法：keygen <目录> | preset-server --root <玩家包目录> --connection <公开连接配置> | publish --source <客户端根目录> --out <发布目录> --key <私钥> --release <递增整数> --version <显示版本> [--channel 100cn-stable] [--notes <说明文件>] [--previous <旧清单>] | configure --root <客户端根目录> --url <HTTPS清单地址> --public-key <公钥>");
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (int i = 1; i + 1 < args.Length; i += 2) options[args[i]] = args[i + 1];
    string Required(string k) => options.TryGetValue("--" + k, out var v) ? v : throw new ArgumentException("缺少 --" + k);
    if (args[0] == "keygen")
    {
        if (args.Length != 2) throw new ArgumentException("keygen 需要一个密钥保存目录。");
        string dir = Path.GetFullPath(args[1]); Directory.CreateDirectory(dir);
        string privateFile = Path.Combine(dir, "update.private.pem"), publicFile = Path.Combine(dir, "update.public.pem");
        if (File.Exists(privateFile) || File.Exists(publicFile)) throw new IOException("密钥文件已存在，不会覆盖。");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using (var output = new FileStream(privateFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(output)) writer.Write(key.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(publicFile, key.ExportSubjectPublicKeyInfoPem());
        Console.WriteLine("发布密钥已生成。私钥只留在发布电脑，客户端只配置公钥。");
    }
    else if (args[0] == "preset-server")
    {
        string root = Path.GetFullPath(Required("root")); string source = Required("connection");
        if (new FileInfo(source).Length > 65536) throw new InvalidDataException("公开连接配置过大。");
        var preset = ServerConnectionPreset.FromConnection(File.ReadAllBytes(source));
        string file = Path.Combine(root, "launcher.settings.json");
        var settings = File.Exists(file) ? JsonFiles.Read<LauncherSettings>(file) : new();
        // Write only public connection identity; never copy arbitrary fields or credentials.
        JsonFiles.Write(file, settings with { InstallDirectory = ".", ServerHost = "", ServerPreset = preset });
        Console.WriteLine("已将公开服务器资料预置到发行包。连同launcher.settings.json分发，玩家只需填写IP。");
    }
    else if (args[0] == "configure")
    {
        string root = Path.GetFullPath(Required("root")); string url = Required("url");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Query.Length > 0) throw new ArgumentException("清单地址必须是无查询参数的HTTPS地址。");
        string file = Path.Combine(root, "launcher.settings.json");
        var settings = File.Exists(file) ? JsonFiles.Read<LauncherSettings>(file) : new();
        string pem = File.ReadAllText(Required("public-key")); using var key = ECDsa.Create(); key.ImportFromPem(pem); _ = key.ExportSubjectPublicKeyInfo();
        if (pem.Contains("PRIVATE KEY", StringComparison.Ordinal) || key.KeySize != 256) throw new ArgumentException("客户端只能配置P-256公钥。");
        JsonFiles.Write(file, settings with { ManifestUrl = url, UpdatePublicKeyPem = pem, Channel = options.GetValueOrDefault("--channel", settings.Channel) });
        Console.WriteLine("已配置登录器的更新源与公钥。");
    }
    else if (args[0] is "check" or "apply")
    {
        string root = Path.GetFullPath(Required("root")); var settings = JsonFiles.Read<LauncherSettings>(Required("config"));
        bool Running() {
            foreach (string name in new[] { "DNF", "ARAD", "100CN启动器", "DnfBridge" })
                foreach (var p in System.Diagnostics.Process.GetProcessesByName(name)) { using (p) {
                    try { if (!p.HasExited && (p.MainModule?.FileName?.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ?? true)) return true; }
                    catch (System.ComponentModel.Win32Exception) { return true; } catch (InvalidOperationException) { }
                } }
            return false;
        }
        using var http = UpdateEngine.CreateHttpClient(); var engine = new UpdateEngine(http, settings, root, Running);
        engine.Recover(); var plan = await engine.CheckAsync();
        if (args[0] == "apply") await engine.ApplyAsync(plan);
        Console.WriteLine(JsonSerializer.Serialize(new { success = true, applied = args[0] == "apply", plan.Manifest.Version, changed = plan.Changed.Count, downloadBytes = plan.DownloadBytes }, JsonFiles.Options));
    }
    else if (args[0] == "publish")
    {
        string root = Path.GetFullPath(Required("source")); string dest = Path.GetFullPath(Required("out"));
        if (!Directory.Exists(root) || Directory.Exists(dest)) throw new IOException("源目录必须存在，发布目录必须是新的独立目录。");
        string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (dest.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) throw new IOException("发布目录不能放在客户端内部。");
        long release = long.Parse(Required("release")); if (release <= 0) throw new ArgumentException("发布序号必须大于零。");
        string channel = options.GetValueOrDefault("--channel", "100cn-stable");
        var files = new List<ReleaseFile>();
        // Only client assets and paired access components; never enumerate the actual game server.
        foreach (string scope in new[] { "客户端", "服务端/100CN典藏启动器", "服务端/单机通信" })
        {
            string directory = PathPolicy.Resolve(root, scope);
            if (!Directory.Exists(directory)) continue;
            var pending = new Stack<string>(); pending.Push(directory);
            while (pending.TryPop(out string? current))
            {
                foreach (string child in Directory.EnumerateDirectories(current))
                {
                    string relative = Path.GetRelativePath(root, child).Replace('\\', '/');
                    if (!PathPolicy.IsProtected(relative)) { PathPolicy.Resolve(root, relative); pending.Push(child); }
                }
                foreach (string p in Directory.EnumerateFiles(current))
                {
                    string relative = Path.GetRelativePath(root, p).Replace('\\', '/');
                    if (PathPolicy.IsProtected(relative)) continue;
                    PathPolicy.Resolve(root, relative);
                    files.Add(new(relative, new FileInfo(p).Length, await Signatures.HashFileAsync(p)));
                }
            }
        }
        if (!files.Any(x => x.Path == "客户端/DNF.exe") || !files.Any(x => x.Path == "客户端/Script.pvf")) throw new InvalidDataException("源目录缺少配套客户端/DNF.exe或Script.pvf。");
        var duplicate = files.GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase).Any(x => x.Count() > 1); if (duplicate) throw new InvalidDataException("有大小写冲突的文件。");
        var manifest = new ReleaseManifest { Release = release, Version = Required("version"), Channel = channel, Files = files.OrderBy(x => x.Path, StringComparer.Ordinal).ToList(), PvfSha256 = files.Single(x => x.Path == "客户端/Script.pvf").Sha256, Notes = options.TryGetValue("--notes", out var notes) ? File.ReadAllLines(notes).Where(x => !string.IsNullOrWhiteSpace(x)).ToArray() : [] };
        if (options.TryGetValue("--previous", out var previous))
        {
            var old = JsonFiles.Read<ReleaseManifest>(previous);
            if (old.Channel != channel || old.Release >= release) throw new InvalidDataException("上一版本的渠道或发布序号不匹配。");
            var currentPaths = files.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            manifest = manifest with { DeletedFiles = old.DeletedFiles.Concat(old.Files.Select(x => x.Path)).Where(x => !currentPaths.Contains(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList() };
            foreach (string p in manifest.DeletedFiles) if (PathPolicy.IsProtected(p)) throw new InvalidDataException("删除名单包含个人文件。");
        }
        Directory.CreateDirectory(Path.Combine(dest, "objects"));
        foreach (var f in files.DistinctBy(x => x.Sha256))
        {
            string target = Path.Combine(dest, "objects", f.Sha256); File.Copy(PathPolicy.Resolve(root, f.Path), target, false);
            if ((await Signatures.HashFileAsync(target)) != f.Sha256) throw new IOException("发布过程中源文件发生变化，不能发布。");
        }
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonFiles.Options);
        byte[] signature = Signatures.Sign(bytes, File.ReadAllText(Required("key")));
        File.WriteAllBytes(Path.Combine(dest, "manifest.json"), bytes); File.WriteAllBytes(Path.Combine(dest, "manifest.json.sig"), signature);
        Console.WriteLine(JsonSerializer.Serialize(new { success = true, manifest.Version, manifest.Release, files = files.Count, bytes = files.Sum(x => x.Size), output = dest }, JsonFiles.Options));
    }
    else throw new ArgumentException("未知命令。");
}
catch (Exception e) { Console.Error.WriteLine(e.Message); Environment.ExitCode = 1; }
