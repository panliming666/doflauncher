using DOFLauncher.Core;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args.Contains("--pure-remote-stdio"))
{
    using var request = JsonDocument.Parse((await Console.In.ReadLineAsync())!);
    bool ok = request.RootElement.GetProperty("account").GetString() == "fixture-user" && request.RootElement.GetProperty("password").GetString() == "fixture-password" && args.Length == 3 && args[1] == "--root" && File.Exists(Path.Combine(args[2], "客户端", "DNF.exe")) && Environment.GetEnvironmentVariable("CN100_MYSQL_CONNECTION") == null;
    Console.WriteLine("CN100_RESULT " + JsonSerializer.Serialize(new { ok, message = ok ? "fixture stdio accepted" : "fixture stdio rejected" }));
    return;
}

int passed = 0; var failed = new List<string>();
async Task Test(string name, Func<Task> action) { try { await action(); passed++; Console.WriteLine("PASS " + name); } catch (Exception ex) { failed.Add(name + ": " + ex); Console.WriteLine("FAIL " + name + " " + ex.Message); } }
static void Assert(bool result, string message = "assertion failed") { if (!result) throw new Exception(message); }
static async Task Reject(Func<Task> action) { try { await action(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or CryptographicException or ArgumentException) { return; } throw new Exception("Expected rejection"); }

await RealmTests.Run(Test);
await IndexTests.Run(Test);
await PreparationTests.Run(Test);
await Test("完整签名清单：只下载变化文件，保留个人配置并同步PVF身份", async () => {
 using var f = new Fixture(); f.Write("客户端/Script.pvf", "old"); f.Write("客户端/keyboard.xml", "personal");
 f.Write("客户端/remote100.json", "{\"host\":\"game.example\",\"port\":18443,\"pvfSha256\":\"old\",\"certificateSha256\":\"keep\"}");
 f.Add("客户端/Script.pvf", "new pvf"); f.Add("客户端/DNF.exe", "fixture-exe"); var p = await f.Check(); Assert(p.Changed.Count == 2);
 await f.Engine.ApplyAsync(p); Assert(f.Read("客户端/Script.pvf") == "new pvf"); Assert(f.Read("客户端/keyboard.xml") == "personal");
 var endpoint = JsonDocument.Parse(f.Read("客户端/remote100.json")).RootElement; Assert(endpoint.GetProperty("host").GetString() == "game.example" && endpoint.GetProperty("certificateSha256").GetString() == "keep"); Assert(endpoint.GetProperty("pvfSha256").GetString() == f.Manifest.PvfSha256);
 Assert(f.Engine.State.Release == 1); Assert((await f.Check()).Changed.Count == 0); Assert(f.Handler.ObjectRequests == 2);
});
await Test("签名篡改不得修改客户端", async () => { using var f = new Fixture(); f.Add("客户端/DNF.exe", "a"); f.Handler.BadSignature = true; await Reject(async () => await f.Check()); Assert(!File.Exists(f.Full("客户端/DNF.exe"))); });
await Test("渠道不匹配拒绝", async () => { using var f = new Fixture(); f.Add("客户端/DNF.exe", "a"); f.Manifest = f.Manifest with { Channel = "other" }; await Reject(async () => await f.Check()); });
await Test("旧发布序号和同序号换包拒绝", async () => { using var f = new Fixture(); f.Add("客户端/DNF.exe", "a"); await f.Engine.ApplyAsync(await f.Check()); f.Manifest = f.Manifest with { Version = "changed" }; await Reject(async () => await f.Check()); f.Manifest = f.Manifest with { Release = 0 }; await Reject(async () => await f.Check()); });
foreach (var path in new[] { "../outside.txt", "客户端/../outside.txt", "C:/outside", "客户端/a:stream", "客户端/CON.txt", "客户端/x.", "客户端\\bad", "客户端/remote100.json", "服务端/privatekey.pem", ".doflauncher/state.json", "客户端/keyboard.xml", "客户端/appsettings.json" })
 await Test("路径隔离 " + path, async () => { using var f = new Fixture(); f.Add(path, "x"); await Reject(async () => await f.Check()); });
await Test("大小写路径碰撞拒绝", async () => { using var f = new Fixture(); f.Add("客户端/a.dat", "a"); f.Add("客户端/A.dat", "b"); await Reject(async () => await f.Check()); });
await Test("断点续传206与文件摘要", async () => { using var f = new Fixture(); f.Add("客户端/a.dat", "123456789abcdef"); var p = await f.Check(); f.Write(".doflauncher/cache/" + p.Changed[0].Sha256 + ".part", "12345"); await f.Engine.ApplyAsync(p); Assert(f.Handler.LastRange == 5); Assert(f.Read("客户端/a.dat") == "123456789abcdef"); });
await Test("不支持Range时从头下载", async () => { using var f = new Fixture(); f.Add("客户端/a.dat", "123456789abcdef"); var p = await f.Check(); f.Write(".doflauncher/cache/" + p.Changed[0].Sha256 + ".part", "12345"); f.Handler.IgnoreRange = true; await f.Engine.ApplyAsync(p); Assert(f.Read("客户端/a.dat") == "123456789abcdef"); });
await Test("损坏下载不会覆盖客户端", async () => { using var f = new Fixture(); f.Write("客户端/a.dat", "old"); f.Add("客户端/a.dat", "12345"); var p = await f.Check(); f.Handler.Corrupt = true; await Reject(() => f.Engine.ApplyAsync(p)); Assert(f.Read("客户端/a.dat") == "old"); Assert(f.Engine.State.Release == 0 && !f.Engine.HasPendingRecovery); });
await Test("下载取消后保留缓存，重试完成而不提前覆盖", async () => { using var f = new Fixture(); f.Write("客户端/a.dat", "old"); f.Add("客户端/a.dat", new string('a', 800000)); var p = await f.Check(); using var cancel = new CancellationTokenSource(); var progress = new SyncProgress(x => { if (x.Phase == "下载更新" && x.Completed > 0) cancel.Cancel(); }); try { await f.Engine.ApplyAsync(p, progress, cancel.Token); throw new Exception("Expected cancellation"); } catch (OperationCanceledException) { } Assert(f.Read("客户端/a.dat") == "old"); Assert(File.Exists(f.Full(".doflauncher/cache/" + p.Changed[0].Sha256 + ".part"))); await f.Engine.ApplyAsync(p); Assert(f.Read("客户端/a.dat").Length == 800000); });
await Test("检查后版本已被其他更新器升级：旧计划不得降级", async () => { using var f = new Fixture(); f.Add("客户端/a.dat", "old release"); var old = await f.Check(); f.Manifest = f.Manifest with { Release = 2, Version = "2", Files = [] }; f.Add("客户端/a.dat", "new release"); await f.Engine.ApplyAsync(await f.Check()); await Reject(() => f.Engine.ApplyAsync(old)); Assert(f.Read("客户端/a.dat") == "new release"); });
await Test("游戏运行时拒绝安装", async () => { using var f = new Fixture(); f.Add("客户端/a.dat", "new"); var p = await f.Check(); f.GameRunning = true; await Reject(() => f.Engine.ApplyAsync(p)); Assert(!File.Exists(f.Full("客户端/a.dat"))); });
await Test("下载完成后再次检查游戏是否启动", async () => { using var f = new Fixture(); f.Add("客户端/a.dat", "new"); var p = await f.Check(); f.Handler.AfterObject = () => f.GameRunning = true; await Reject(() => f.Engine.ApplyAsync(p)); Assert(!File.Exists(f.Full("客户端/a.dat"))); });
await Test("安装中途失败恢复旧文件及版本", async () => { using var f = new Fixture(); f.Write("客户端/a.dat", "old a"); f.Write("客户端/b.dat", "old b"); f.Add("客户端/a.dat", "new a"); f.Add("客户端/b.dat", "new b"); var p = await f.Check(); var crash = new SyncProgress(x => { if (x.Phase == "安装更新" && x.Completed == 1) throw new IOException("simulated write failure"); }); await Reject(() => f.Engine.ApplyAsync(p, crash)); Assert(f.Read("客户端/a.dat") == "old a" && f.Read("客户端/b.dat") == "old b"); Assert(f.Engine.State.Release == 0 && !f.Engine.HasPendingRecovery); });
await Test("中断恢复：替换旧文件，移除新建文件", async () => { using var f = new Fixture(); string id = Guid.NewGuid().ToString("N"); string backup = ".doflauncher/backups/" + id + "/0"; f.Write(backup, "old"); f.Write("客户端/a.dat", "new"); f.Write("客户端/new.dat", "new"); var ops = new List<UpdateOperation> { new("客户端/a.dat", true, "backups/" + id + "/0", await Signatures.HashFileAsync(f.Full(backup))), new("客户端/new.dat", false, "backups/" + id + "/1", "") }; JsonFiles.Write(f.Full(".doflauncher/transaction.json"), new UpdateJournal(id, ops)); f.Engine.Recover(); Assert(f.Read("客户端/a.dat") == "old" && !File.Exists(f.Full("客户端/new.dat")) && !f.Engine.HasPendingRecovery); });
await Test("缺失恢复备份时保留现场并拒绝启动前更新", async () => { using var f = new Fixture(); string id = Guid.NewGuid().ToString("N"); f.Write("客户端/a.dat", "new"); JsonFiles.Write(f.Full(".doflauncher/transaction.json"), new UpdateJournal(id, [new("客户端/a.dat", true, "backups/" + id + "/0", new string('0',64))])); await Reject(() => Task.Run(f.Engine.Recover)); Assert(f.Engine.HasPendingRecovery && f.Read("客户端/a.dat") == "new"); });
await Test("只删除已托管文件，保留额外本地文件", async () => { using var f = new Fixture(); f.Add("客户端/a.dat", "a"); await f.Engine.ApplyAsync(await f.Check()); f.Write("客户端/local.dat", "keep"); f.Manifest = f.Manifest with { Release = 2, Version = "2", Files = [] }; f.Add("客户端/b.dat", "b"); await f.Engine.ApplyAsync(await f.Check()); Assert(!File.Exists(f.Full("客户端/a.dat")) && f.Read("客户端/local.dat") == "keep"); });
await Test("安装锁阻止两个更新器同时执行", async () => { using var f = new Fixture(); f.Add("客户端/a.dat", "a"); using var lease = f.Engine.AcquireInstallLock(); await Reject(async () => await f.Check()); });
await Test("修复执行完整摘要校验：可发现同大小同时间戳的损坏文件", async () => { using var f = new Fixture(); f.Add("客户端/a.dat", "original"); await f.Engine.ApplyAsync(await f.Check()); await f.Check(); string path = f.Full("客户端/a.dat"); var time = File.GetLastWriteTimeUtc(path); f.Write("客户端/a.dat", "modified"); File.SetLastWriteTimeUtc(path, time); var p = await f.Engine.CheckAsync(forceVerify:true); Assert(p.Changed.Count == 1); await f.Engine.ApplyAsync(p); Assert(f.Read("客户端/a.dat") == "original"); });
await Test("文件被占用时在提交前拒绝，原文件保持", async () => { using var f = new Fixture(); f.Write("客户端/a.dat", "old"); f.Add("客户端/a.dat", "new"); var p = await f.Check(); using var held = new FileStream(f.Full("客户端/a.dat"), FileMode.Open, FileAccess.Read, FileShare.Read); await Reject(() => f.Engine.ApplyAsync(p)); Assert(f.Read("客户端/a.dat") == "old" && !f.Engine.HasPendingRecovery); });
await Test("真实HTTP回环服务器：签名请求、Range续传、内容完整性", async () => {
 using var f = new Fixture(); f.Add("客户端/a.dat", "1234567890abcdef"); await using var server = new LoopbackServer(f.Handler);
 var config = f.Settings with { ManifestUrl = server.BaseUrl + "manifest.json" }; using var client = UpdateEngine.CreateHttpClient(); var e = new UpdateEngine(client, config, f.Root, () => false);
 var plan = await e.CheckAsync(); f.Write(".doflauncher/cache/" + plan.Changed[0].Sha256 + ".part", "1234"); await e.ApplyAsync(plan);
 Assert(f.Handler.LastRange == 4 && f.Read("客户端/a.dat") == "1234567890abcdef");
});
await Test("C#启动宿主契约：凭据仅走stdin、清除MySQL环境、解析成功结果", async () => { using var f = new HostFixture(); string result = await f.Game.LaunchAsync("fixture-user", "fixture-password", CancellationToken.None); Assert(result == "fixture stdio accepted"); });
await Test("C#启动宿主契约：ok=false不能视为启动成功", async () => { using var f = new HostFixture(); await Reject(() => f.Game.LaunchAsync("fixture-user", "rejected-password", CancellationToken.None)); });
await Test("导入官方connection.json与原remote100.json两种格式", () => { var original = new CN100.Transport.RemoteEndpoint { Host = "game.example", Port = 18443, CertificateSha256 = new string('a',64), PvfSha256 = new string('b',64) }; byte[] flat = JsonSerializer.SerializeToUtf8Bytes(original, JsonFiles.Options); byte[] wrapped = JsonSerializer.SerializeToUtf8Bytes(new { endpoint = original, gmUrl = "https://game.example/", password = "synthetic-not-imported" }, JsonFiles.Options); var a = DOFLauncher.ConnectionSettingsStore.ParseConnection(flat); var b = DOFLauncher.ConnectionSettingsStore.ParseConnection(wrapped); Assert(a.Host == b.Host && b.CertificateSha256 == original.CertificateSha256); return Task.CompletedTask; });
await Test("客户端子目录自动识别整包根目录", () => { using var f = new Fixture(); f.Write("客户端/DNF.exe", "fixture"); string found = DOFLauncher.ConnectionSettingsStore.NormalizeInstallRoot(f.Full("客户端"), AppContext.BaseDirectory); Assert(found.Equals(f.Root, StringComparison.OrdinalIgnoreCase)); return Task.CompletedTask; });
await Test("保存服务器IP与端口：保留证书、PVF和原有附加字段", () => { using var f = new Fixture(); f.Write("客户端/DNF.exe", "fixture"); f.Write("客户端/remote100.json", "{\"host\":\"old.example\",\"custom\":\"keep\"}"); var settings = f.Settings with { InstallDirectory = f.Root, ManifestUrl = "", DevelopmentLoopbackHttp = false }; var endpoint = new CN100.Transport.RemoteEndpoint { Host = "new.example", Port = 19000, CertificateSha256 = new string('a',64), PvfSha256 = new string('b',64) }; DOFLauncher.ConnectionSettingsStore.Save(f.Full("launcher.settings.json"), settings, endpoint, () => false); var saved = DOFLauncher.ConnectionSettingsStore.ParseConnection(File.ReadAllBytes(f.Full("客户端/remote100.json"))); Assert(saved.Host == "new.example" && saved.Port == 19000 && saved.CertificateSha256 == endpoint.CertificateSha256 && saved.PvfSha256 == endpoint.PvfSha256); Assert(f.Read("客户端/remote100.json").Contains("keep")); Assert(JsonFiles.Read<LauncherSettings>(f.Full("launcher.settings.json")).InstallDirectory == f.Root); return Task.CompletedTask; });
await Test("无效服务器信息不写入配置", async () => { using var f = new Fixture(); f.Write("客户端/DNF.exe", "fixture"); f.Write("客户端/remote100.json", "original"); var settings = f.Settings with { InstallDirectory = f.Root, ManifestUrl = "" }; var endpoint = new CN100.Transport.RemoteEndpoint { Host = "bad host", Port = 0 }; await Reject(() => Task.Run(() => DOFLauncher.ConnectionSettingsStore.Save(f.Full("launcher.settings.json"), settings, endpoint, () => false))); Assert(f.Read("客户端/remote100.json") == "original" && !File.Exists(f.Full("launcher.settings.json"))); });
await Test("设置保存失败后恢复原连接文件", async () => { using var f = new Fixture(); f.Write("客户端/DNF.exe", "fixture"); string original = "{\"host\":\"old.example\"}"; f.Write("客户端/remote100.json", original); Directory.CreateDirectory(f.Full("blocked.json")); var settings = f.Settings with { InstallDirectory = f.Root, ManifestUrl = "" }; var endpoint = new CN100.Transport.RemoteEndpoint { Host = "new.example", Port = 18443, CertificateSha256 = new string('a',64), PvfSha256 = new string('b',64) }; await Reject(() => Task.Run(() => DOFLauncher.ConnectionSettingsStore.Save(f.Full("blocked.json"), settings, endpoint, () => false))); Assert(f.Read("客户端/remote100.json") == original); });
await Test("游戏运行时禁止改连接配置", async () => { using var f = new Fixture(); f.Write("客户端/DNF.exe", "fixture"); var settings = f.Settings with { InstallDirectory = f.Root, ManifestUrl = "" }; await Reject(() => Task.Run(() => DOFLauncher.ConnectionSettingsStore.Save(f.Full("launcher.settings.json"), settings, null, () => true))); Assert(!File.Exists(f.Full("launcher.settings.json"))); });
await Test("只接受更新公钥，不保存私钥", async () => { using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); await Reject(() => Task.Run(() => DOFLauncher.ConnectionSettingsStore.ValidatePublicKey(key.ExportPkcs8PrivateKeyPem()))); Assert(DOFLauncher.ConnectionSettingsStore.ValidatePublicKey(key.ExportSubjectPublicKeyInfoPem()).Contains("PUBLIC KEY")); });
await Test("普通网盘分享页不可误设为直达更新清单", async () => { using var f = new Fixture(); var settings = f.Settings with { ManifestUrl = "https://example.com/share/abc" }; await Reject(() => Task.Run(() => DOFLauncher.ConnectionSettingsStore.ValidateUpdateSettings(settings))); DOFLauncher.ConnectionSettingsStore.ValidateUpdateSettings(settings with { ManifestUrl = "https://updates.example.com/100cn/manifest.json" }); });
await Test("维护者预置后，玩家只填IP即可生成配套连接文件", () => { using var f = new Fixture(); f.Write("客户端/DNF.exe", "fixture"); var preset = new ServerConnectionPreset { Port = 19001, CertificateSha256 = new string('a',64), PvfSha256 = new string('b',64) }; var settings = new LauncherSettings { InstallDirectory = f.Root, ServerHost = "game.example", ServerPreset = preset }; var saved = DOFLauncher.ConnectionSettingsStore.SavePlayerSettings(f.Full("launcher.settings.json"), settings, () => false); var endpoint = DOFLauncher.ConnectionSettingsStore.ParseConnection(File.ReadAllBytes(f.Full("客户端/remote100.json"))); Assert(saved.ServerHost == "game.example" && endpoint.Host == "game.example" && endpoint.Port == 19001 && endpoint.CertificateSha256 == preset.CertificateSha256 && endpoint.PvfSha256 == preset.PvfSha256); return Task.CompletedTask; });
await Test("尚未部署时可保存IP，但不伪造服务器身份", async () => { using var f = new Fixture(); f.Write("客户端/DNF.exe", "fixture"); var settings = new LauncherSettings { InstallDirectory = f.Root, ServerHost = "game.example" }; var saved = DOFLauncher.ConnectionSettingsStore.SavePlayerSettings(f.Full("launcher.settings.json"), settings, () => false); Assert(saved.ServerHost == "game.example" && saved.ServerPreset == null && !File.Exists(f.Full("客户端/remote100.json"))); await Reject(() => Task.Run(() => new DOFLauncher.GameAdapter(saved, f.Root).Endpoint())); });
await Test("预置工具只提取公开字段，不复制IP、密码或其他字段", () => { var connection = new { endpoint = new { host = "private-fixture.example", port = 18443, certificateSha256 = new string('a',64), pvfSha256 = new string('b',64) }, password = "synthetic-do-not-copy", privateKey = "synthetic-do-not-copy" }; var preset = ServerConnectionPreset.FromConnection(JsonSerializer.SerializeToUtf8Bytes(connection, JsonFiles.Options)); string output = JsonSerializer.Serialize(preset, JsonFiles.Options); Assert(!output.Contains("private-fixture") && !output.Contains("synthetic") && !output.Contains("password") && preset.Port == 18443); return Task.CompletedTask; });
await Test("新安装先完成资源更新，随后按预置自动生成最新版PVF身份", async () => { using var f = new Fixture(); f.Add("客户端/DNF.exe", "fixture"); f.Add("客户端/Script.pvf", "new-pvf"); await f.Engine.ApplyAsync(await f.Check()); var settings = new LauncherSettings { InstallDirectory = f.Root, ServerHost = "game.example", ServerPreset = new() { Port = 18443, CertificateSha256 = new string('a',64), PvfSha256 = new string('b',64) } }; DOFLauncher.ConnectionSettingsStore.SavePlayerSettings(f.Full("launcher.settings.json"), settings, () => false); var endpoint = DOFLauncher.ConnectionSettingsStore.ParseConnection(File.ReadAllBytes(f.Full("客户端/remote100.json"))); Assert(endpoint.PvfSha256 == f.Manifest.PvfSha256 && endpoint.CertificateSha256 == new string('a',64)); });
await Test("自动读取旧客户端资料时保持新版PVF及预置证书", () => { using var f = new Fixture(); f.Write("客户端/DNF.exe", "fixture"); f.Write("客户端/remote100.json", JsonSerializer.Serialize(new { host = "old.example", port = 18443, certificateSha256 = new string('a',64), pvfSha256 = new string('c',64) })); var settings = new LauncherSettings { InstallDirectory = f.Root, ServerHost = "new.example", ServerPreset = new() { Port = 18443, CertificateSha256 = new string('a',64), PvfSha256 = new string('b',64) } }; var endpoint = DOFLauncher.ConnectionSettingsStore.ResolveEndpoint(settings,f.Root)!; Assert(endpoint.Host == "new.example" && endpoint.PvfSha256 == new string('c',64) && endpoint.CertificateSha256 == new string('a',64)); return Task.CompletedTask; });
await Test("预置身份优先，不能被旧连接文件中的不同证书覆盖", () => { using var f = new Fixture(); f.Write("客户端/remote100.json", JsonSerializer.Serialize(new { host = "old.example", port = 18443, certificateSha256 = new string('a',64), pvfSha256 = new string('c',64) })); var settings = new LauncherSettings { ServerHost = "new.example", ServerPreset = new() { Port = 18443, CertificateSha256 = new string('b',64), PvfSha256 = new string('d',64) } }; var endpoint = DOFLauncher.ConnectionSettingsStore.ResolveEndpoint(settings,f.Root)!; Assert(endpoint.CertificateSha256 == new string('b',64) && endpoint.PvfSha256 == new string('d',64)); return Task.CompletedTask; });
await Test("无连接文件时，预置模式仍能生成配置并调用C#模拟宿主", async () => { using var f = new HostFixture(usePreset:true); Assert(!File.Exists(Path.Combine(f.Root,"客户端","remote100.json"))); string result = await f.Game.LaunchAsync("fixture-user", "fixture-password", CancellationToken.None); Assert(result == "fixture stdio accepted" && File.Exists(Path.Combine(f.Root,"客户端","remote100.json"))); });
await Test("手动更新PVF后仍启动：提交真实摘要并保持原证书", async () => {
 using var f = new HostFixture(usePreset:true);
 string pvf = Path.Combine(f.Root,"客户端","Script.pvf"), endpointPath = Path.Combine(f.Root,"客户端","remote100.json");
 byte[] first = Encoding.UTF8.GetBytes("manually-updated-pvf"); File.WriteAllBytes(pvf, first);
 string result = await f.Game.LaunchAsync("fixture-user", "fixture-password", CancellationToken.None);
 Assert(result == "fixture stdio accepted");
 var endpoint = DOFLauncher.ConnectionSettingsStore.ParseConnection(File.ReadAllBytes(endpointPath));
 Assert(endpoint.PvfSha256 == Signatures.Hash(first) && endpoint.CertificateSha256 == new string('a',64) && endpoint.Host == "127.0.0.1" && endpoint.Port == 18443);
 byte[] second = Encoding.UTF8.GetBytes("later-pvf"); File.WriteAllBytes(pvf, second);
 result = await f.Game.LaunchAsync("fixture-user", "fixture-password", CancellationToken.None);
 Assert(result == "fixture stdio accepted");
 endpoint = DOFLauncher.ConnectionSettingsStore.ParseConnection(File.ReadAllBytes(endpointPath));
 Assert(endpoint.PvfSha256 == Signatures.Hash(second) && endpoint.CertificateSha256 == new string('a',64)); Assert(File.ReadAllBytes(pvf).SequenceEqual(second)); Assert(!Directory.Exists(Path.Combine(f.Root, "客户端", "extend")));
});
await Test("缺失PVF仍明确报告客户端不完整", async () => {
 using var f = new HostFixture(usePreset:true);
 File.Delete(Path.Combine(f.Root,"客户端","Script.pvf"));
 await Reject(() => f.Game.LaunchAsync("fixture-user", "fixture-password", CancellationToken.None));
 Assert(!File.Exists(Path.Combine(f.Root,"客户端","remote100.json")));
});
await Test("分离式登录器：多个客户端共用原组件，切换不复制也不改桥接配置", () => {
 using var package = new Fixture(); using var game = new Fixture(); using var other = new Fixture();
 WriteBridge(package, "Runtime"); WriteClient(game); WriteClient(other);
 foreach (var g in new[]{game,other}) {
  string selected = DOFLauncher.ConnectionSettingsStore.NormalizeInstallRoot(g.Full("客户端/DNF.exe"), package.Root);
  Assert(selected.Equals(g.Root, StringComparison.OrdinalIgnoreCase));
  var settings = new LauncherSettings { InstallDirectory = selected, ServerHost = "game.example", ServerPreset = new() { Port=18443, CertificateSha256=new string('a', 64), PvfSha256=new string('b', 64) } };
  DOFLauncher.ConnectionSettingsStore.SavePlayerSettings(package.Full("launcher.settings.json"), settings, () => false);
  var paths = new DOFLauncher.RemoteHost.RemoteLaunchPaths(g.Root, package.Root);
  paths.Validate();
  Assert(paths.Bridge==package.Full("Runtime/单机通信/DnfBridge.exe") && paths.Client==g.Full("客户端"));
  Assert(!Directory.Exists(g.Full("服务端")) && !Directory.Exists(g.Full("Runtime")));
  Assert(g.Read("客户端/DNF.exe") == "fixture" && package.Read("Runtime/单机通信/Config/launcher.json")==BridgeJson());
 }
 return Task.CompletedTask;
});
await Test("完整旧版、同级组件、旧便携包都按来源选择", () => {
 using var game = new Fixture(); using var package = new Fixture();
 WriteClient(game); WriteBridge(game,"服务端");
 new DOFLauncher.RemoteHost.RemoteLaunchPaths(game.Root,package.Root).Validate(false);
 WriteBridge(package,"服务端");
 Assert(DOFLauncher.PortableAccess.ComponentRoot(package.Root,game.Root)==package.Full("服务端"));
 WriteBridge(package,".");
 Assert(DOFLauncher.PortableAccess.ComponentRoot(package.Root,game.Root)==package.Root);
 var launcher=game.Full("登录器");
 Assert(DOFLauncher.PortableAccess.ResolveInstallDirectory(".",launcher)==game.Root);
 Assert(DOFLauncher.PortableAccess.ResolveInstallDirectory(game.Root,package.Root)==game.Root);
 Assert(PathPolicy.IsProtected("登录器/单机通信/DnfBridge.dll"));
 return Task.CompletedTask;
});
await Test("组件不齐或配置错配时拒绝混用，游戏资源原样保留", async () => {
 using var package = new Fixture(); using var game = new Fixture();
 WriteClient(game); WriteBridge(game,"服务端");
 package.Write("Runtime/单机通信/DnfBridge.exe","partial");
 await Reject(()=>Task.Run(()=>DOFLauncher.PortableAccess.ValidateBundle(package.Root,game.Root)));
 WriteBridge(package,"Runtime");
 foreach(var broken in new[]{BridgeJson().Replace("7001","7100"),BridgeJson().Replace("客户端","其他目录")}) {
  package.Write("Runtime/单机通信/Config/launcher.json",broken);
  await Reject(()=>Task.Run(()=>DOFLauncher.PortableAccess.ValidateBundle(package.Root,game.Root)));
 }
 Assert(game.Read("服务端/单机通信/DnfBridge.exe")=="bundle" && game.Read("客户端/Script.pvf")=="fixture");
});
await Test("启动进度只读本次进程，区分频道和游戏连接，忽略旧日志和相邻 PID", () => {
 using var game = new Fixture();
 const string broker="客户端/runtime/remote-broker.log";
 game.Write(broker,"opened port=20003 owner=42 bridge=7\n");
 long offset=DOFLauncher.StartupTrace.BrokerLength(game.Root);
 DateTime start=DateTime.UtcNow;
 var trace=new DOFLauncher.StartupTrace(game.Root,42,start,offset);
 game.Write("客户端/runtime/Logs/20000101T0000000000000Z-p42-client.log","INIT>> initRDAR is Finished");
 Assert(trace.Poll()==DOFLauncher.BootStage.Process);
 string file="客户端/runtime/Logs/"+start.ToString("yyyyMMdd'T'HHmmssfffffff'Z'", System.Globalization.CultureInfo.InvariantCulture)+"-p42-client.log";
 game.Write(file,"INIT NPK>> NPK Initial Step1 Finish");
 Assert(trace.Poll()==DOFLauncher.BootStage.ImageIndex);
 game.Write(file,"INIT>> AudioManager is Finished");
 File.AppendAllText(game.Full(broker),"opened port=20003 owner=420 bridge=8\n");
 Assert(trace.Poll()==DOFLauncher.BootStage.Interface);
 File.AppendAllText(game.Full(broker),"opened port=7001 owner=42 bridge=8\n");
 Assert(trace.Poll()==DOFLauncher.BootStage.Connected);
 game.Write(file,"CHANNEL INFORM>>>> try connect normal channel");
 Assert(trace.Poll()==DOFLauncher.BootStage.PreparingGame);
 File.AppendAllText(game.Full(broker),"opened port=20003 owner=42 bridge=8\n");
 Assert(trace.Poll()==DOFLauncher.BootStage.Game);
 return Task.CompletedTask;
});
Console.WriteLine(JsonSerializer.Serialize(new { passed, failed = failed.Count, failures = failed })); Environment.ExitCode = failed.Count == 0 ? 0 : 1;

static void WriteClient(Fixture game)
{
 foreach(string file in new[] { "DNF.exe", "Script.pvf", "100Plugins/us100_client.dll", "100Plugins/100CN.dll", "100Plugins/100CNPlugins.dll" })
  game.Write("客户端/"+file,"fixture");
}
static string BridgeJson() => """{"mode":"online","clientDirectory":"../../客户端","serverAddress":"127.0.0.1:7001","server":{"host":"127.0.0.1","port":7001}}""";
static void WriteBridge(Fixture package, string prefix)
{
 foreach (string file in new[] { "DnfBridge.exe", "DnfBridge.dll", "DnfBridge.deps.json", "DnfBridge.runtimeconfig.json", "coreclr.dll" })
  package.Write(prefix+"/单机通信/"+file,"bundle");
 package.Write(prefix+"/单机通信/Config/launcher.json",BridgeJson());
}

sealed class SyncProgress(Action<UpdateProgress> action) : IProgress<UpdateProgress> { public void Report(UpdateProgress p) => action(p); }
sealed class HostFixture : IDisposable
{
 readonly string root = Path.Combine(Path.GetTempPath(), "doflauncher-host-" + Guid.NewGuid().ToString("N")); readonly string? oldRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT"); readonly string? oldMysql = Environment.GetEnvironmentVariable("CN100_MYSQL_CONNECTION");
 public DOFLauncher.GameAdapter Game { get; }
 public string Root => root;
 public HostFixture(bool usePreset = false)
 {
  var settings = new LauncherSettings(); string dir = Path.Combine(root, "test-host"); Directory.CreateDirectory(dir); Directory.CreateDirectory(Path.Combine(root, "客户端"));
  foreach (string name in new[] { "DOFLauncher.Tests.exe", "DOFLauncher.Tests.dll", "DOFLauncher.Tests.deps.json", "DOFLauncher.Tests.runtimeconfig.json", "DOFLauncher.Core.dll" }) File.Copy(Path.Combine(AppContext.BaseDirectory,name), Path.Combine(dir, name == "DOFLauncher.Tests.exe" ? "PureHostFixture.exe" : name));
  File.WriteAllText(Path.Combine(root, "客户端", "DNF.exe"), "synthetic-not-executed"); byte[] pvf = Encoding.UTF8.GetBytes("synthetic-pvf"); File.WriteAllBytes(Path.Combine(root, "客户端", "Script.pvf"), pvf);
  if (usePreset) settings = settings with { ServerHost = "127.0.0.1", ServerPreset = new() { Port = 18443, CertificateSha256 = new string('a',64), PvfSha256 = Signatures.Hash(pvf) } };
  else JsonFiles.Write(Path.Combine(root, "客户端", "remote100.json"), new CN100.Transport.RemoteEndpoint { Host = "127.0.0.1", Port = 18443, CertificateSha256 = new string('a',64), PvfSha256 = Signatures.Hash(pvf) });
  string runtimeRoot = Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")); Environment.SetEnvironmentVariable("DOTNET_ROOT", runtimeRoot); Environment.SetEnvironmentVariable("CN100_MYSQL_CONNECTION", "synthetic-not-forwarded");
  Game = new(settings, root, Path.Combine(dir,"PureHostFixture.exe"));
 }
 public void Dispose() {
  Environment.SetEnvironmentVariable("DOTNET_ROOT", oldRoot); Environment.SetEnvironmentVariable("CN100_MYSQL_CONNECTION", oldMysql);
  if (!Path.GetFullPath(root).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(root).StartsWith("doflauncher-host-", StringComparison.Ordinal)) throw new Exception("Unexpected fixture path");
  for (int i = 0; ; i++) { try { Directory.Delete(root, true); break; } catch (Exception e) when (i < 100 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(20); } }
 }
}
sealed class Fixture : IDisposable
{
 public string Root { get; } = Path.Combine(Path.GetTempPath(), "doflauncher-test-" + Guid.NewGuid().ToString("N"));
 public ReleaseManifest Manifest { get; set; } = new() { Release = 1, Version = "1" };
 public ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
 public MemoryHandler Handler { get; } public LauncherSettings Settings { get; } public UpdateEngine Engine { get; } public bool GameRunning;
 public Fixture() { Directory.CreateDirectory(Root); Settings = new() { ManifestUrl = "http://127.0.0.1:19991/manifest.json", DevelopmentLoopbackHttp = true, UpdatePublicKeyPem = Key.ExportSubjectPublicKeyInfoPem() }; Handler = new(this); Engine = new(new HttpClient(Handler), Settings, Root, () => GameRunning); }
 public void Add(string path, string content) { byte[] bytes = Encoding.UTF8.GetBytes(content); string hash = Signatures.Hash(bytes); Handler.Objects[hash] = bytes; Manifest.Files.Add(new(path, bytes.Length, hash)); if (path == "客户端/Script.pvf") Manifest = Manifest with { PvfSha256 = hash }; }
 public string Full(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
 public void Write(string relative, string content) { string p = Full(relative); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, content, new UTF8Encoding(false)); }
 public string Read(string p) => File.ReadAllText(Full(p)); public Task<UpdatePlan> Check() => Engine.CheckAsync();
 public void Dispose() { Key.Dispose(); if (Directory.Exists(Root)) Directory.Delete(Root, true); }
}
sealed class MemoryHandler(Fixture fixture) : HttpMessageHandler
{
 public Dictionary<string, byte[]> Objects { get; } = []; public bool BadSignature, Corrupt, IgnoreRange; public long? LastRange; public int ObjectRequests; public Action? AfterObject;
 public HttpResponseMessage Respond(HttpRequestMessage req)
 {
  string path = req.RequestUri!.AbsolutePath; byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(fixture.Manifest, JsonFiles.Options); byte[] body; var status = HttpStatusCode.OK; long? range = null; long full = 0;
  if (path.EndsWith("manifest.json.sig")) { body = fixture.Key.SignData(manifest, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence); if (BadSignature) body[0] ^= 1; }
  else if (path.EndsWith("manifest.json")) body = manifest;
  else { body = Objects[Path.GetFileName(path)].ToArray(); full = body.Length; ObjectRequests++; LastRange = req.Headers.Range?.Ranges.First().From; if (LastRange.HasValue && !IgnoreRange) { range = LastRange; body = body[(int)range.Value..]; status = HttpStatusCode.PartialContent; } if (Corrupt && body.Length > 0) body[0] ^= 1; AfterObject?.Invoke(); }
  var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(body) }; if (range.HasValue) response.Content.Headers.ContentRange = new(range.Value, full - 1, full); return response;
 }
 protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Respond(request));
}
sealed class LoopbackServer : IAsyncDisposable
{
 readonly TcpListener listener = new(IPAddress.Loopback, 0); readonly CancellationTokenSource stop = new(); readonly Task task; readonly MemoryHandler handler; public string BaseUrl { get; }
 public LoopbackServer(MemoryHandler handler) { this.handler = handler; listener.Start(); BaseUrl = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/"; task = Run(); }
 async Task Run()
 {
  try { while (!stop.IsCancellationRequested) { using var client = await listener.AcceptTcpClientAsync(stop.Token); using var stream = client.GetStream(); using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, true); string request = (await reader.ReadLineAsync(stop.Token))!; var msg = new HttpRequestMessage(HttpMethod.Get, BaseUrl.TrimEnd('/') + request.Split(' ')[1]); string? line; while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(stop.Token))) { if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) msg.Headers.Range = System.Net.Http.Headers.RangeHeaderValue.Parse(line[6..].Trim()); }
    using var response = handler.Respond(msg); byte[] body = await response.Content.ReadAsByteArrayAsync(stop.Token); string headers = $"HTTP/1.1 {(int)response.StatusCode} OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n" + (response.Content.Headers.ContentRange == null ? "" : "Content-Range: " + response.Content.Headers.ContentRange + "\r\n") + "\r\n"; await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), stop.Token); await stream.WriteAsync(body, stop.Token); } }
  catch (OperationCanceledException) when (stop.IsCancellationRequested) { } catch (SocketException) when (stop.IsCancellationRequested) { }
 }
 public async ValueTask DisposeAsync() { stop.Cancel(); listener.Stop(); await task; stop.Dispose(); }
}

