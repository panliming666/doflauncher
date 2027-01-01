using CN100.Transport;
using DOFLauncher;
using DOFLauncher.Core;

static class RealmTests
{
    sealed class Pair : IDisposable
    {
        internal readonly HostFixture Fixture = new();
        internal bool Running;
        internal string Root => Fixture.Root;
        internal string Live => Path.Combine(Root, "客户端","Script.pvf");
        internal string Connection => Path.Combine(Root, "客户端","remote100.json");
        internal string Import => Path.Combine(Root,"成长服.pvf");
        internal string Cache(string file) => Path.Combine(Root,".doflauncher","realms",file);
        internal readonly byte[] Original, OriginalConfig;
        internal readonly RemoteEndpoint Growth;
        internal readonly RealmStore Realms;

        internal Pair()
        {
            File.WriteAllText(Import,"growth");
            Original = File.ReadAllBytes(Live);
            OriginalConfig = File.ReadAllBytes(Connection);
            Growth = new() { Host = "127.0.0.1", Port = 38500, CertificateSha256 = new string('b',64),
                PvfSha256 = Signatures.Hash(File.ReadAllBytes(Import)) };
            Realms = new(Root,new(),() => Running);
        }
        internal Task Configure() => Realms.ImportAsync(Growth,Import,default);
        internal Task Switch(bool growth = true) => Realms.SwitchAsync(growth,default);
        internal void CheckOriginal()
        {
            Assert(!Realms.Pending && !Realms.IsGrowth && File.ReadAllBytes(Live).SequenceEqual(Original)
                && File.ReadAllBytes(Connection).SequenceEqual(OriginalConfig));
        }
        public void Dispose() => Fixture.Dispose();
    }

    static void Assert(bool ok) { if (!ok) throw new Exception("区服状态与预期不一致"); }
    static async Task Reject(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or OperationCanceledException) { return; }
        throw new Exception("未拦截不一致的区服操作");
    }

    internal static async Task Run(Func<string,Func<Task>,Task> test)
    {
        await test("切服：同一客户端往返、记住选择、恢复原始连接文件", async () =>
        {
            using var pair = new Pair();
            await pair.Configure();
            File.Delete(pair.Import);
            for (int i = 0; i < 2; i++)
            {
                await pair.Switch();
                var reopened = new RealmStore(pair.Root,new(),() => false);
                Assert(RealmStore.Matches(pair.Growth,reopened.Selected()!) && File.ReadAllText(pair.Live) == "growth");
                var game = new GameAdapter(new(),pair.Root,Path.Combine(pair.Root,"test-host","PureHostFixture.exe"),reopened.Selected());
                Assert((await game.LaunchAsync("fixture-user","fixture-password",default)).Contains("accepted"));
                await Reject(() => pair.Fixture.Game.LaunchAsync("fixture-user","fixture-password",default));
                await pair.Switch(false);
                pair.CheckOriginal();
                await Reject(() => game.LaunchAsync("fixture-user","fixture-password",default));
            }
        });
        await test("切服：拒绝错包、同一地址和损坏的缓存", async () =>
        {
            using var pair = new Pair();
            await Reject(() => pair.Realms.ImportAsync(pair.Growth,pair.Live,default));
            pair.Growth.Port = 18443;
            await Reject(pair.Configure);
            pair.Growth.Port = 38500;
            await pair.Configure();
            File.WriteAllText(pair.Cache(pair.Growth.PvfSha256 + ".pvf"),"invalid");
            await Reject(() => pair.Switch());
            pair.CheckOriginal();
        });
        await test("切服：游戏占用、跨窗口互斥、中断更新、取消", async () =>
        {
            using var pair = new Pair();
            await pair.Configure();
            pair.Running = true;
            await Reject(() => pair.Switch());
            pair.Running = false;
            using (ConnectionSettingsStore.AcquireConnectionLock(pair.Root))
                await Reject(() => pair.Switch());
            await Reject(() => pair.Realms.SwitchAsync(true,new CancellationToken(true)));
            File.WriteAllText(Path.Combine(pair.Root,".doflauncher","transaction.json"),"{}");
            await Reject(() => pair.Switch());
            pair.CheckOriginal();
        });
        await test("切服：写入连接失败后还原，修复可重复执行", async () =>
        {
            using var pair = new Pair();
            await pair.Configure();
            using (File.Open(pair.Connection,FileMode.Open,FileAccess.Read,FileShare.Read))
                await Reject(() => pair.Switch());
            pair.CheckOriginal();
            await pair.Realms.RecoverAsync();
            await pair.Realms.RecoverAsync();
            pair.CheckOriginal();
        });
        await test("切服：进程中断后重开，恢复完整的原区服", async () =>
        {
            using var pair = new Pair();
            await pair.Configure();
            await pair.Switch();
            JsonFiles.Write(pair.Cache("pending.json"),new RealmStore.Journal(null,Signatures.Hash(pair.Original),pair.OriginalConfig));
            var reopened = new RealmStore(pair.Root,new(),() => false);
            await Reject(() => pair.Fixture.Game.RegisterAsync("fixture-user","fixture-password",default));
            await reopened.RecoverAsync();
            pair.CheckOriginal();
        });
        await test("切服：资源被改动时禁止登录，仍可恢复正式服", async () =>
        {
            using var pair = new Pair();
            await pair.Configure();
            await pair.Switch();
            File.WriteAllText(pair.Live,"damaged");
            var game = new GameAdapter(new(),pair.Root,Path.Combine(pair.Root,"test-host","PureHostFixture.exe"),pair.Growth);
            await Reject(() => game.LaunchAsync("fixture-user","fixture-password",default));
            await pair.Switch(false);
            pair.CheckOriginal();
            await pair.Switch();
            Assert(File.ReadAllText(pair.Live) == "growth");
        });
        await test("切服：预置版首次使用无连接文件也能往返", async () =>
        {
            using var pair = new Pair();
            var settings = new LauncherSettings { ServerHost = "127.0.0.1",
                ServerPreset = ServerConnectionPreset.FromConnection(pair.OriginalConfig) };
            File.Delete(pair.Connection);
            var realms = new RealmStore(pair.Root,settings,() => false);
            await realms.ImportAsync(pair.Growth,pair.Import,default);
            await realms.SwitchAsync(true,default);
            Assert(RealmStore.Matches(realms.Selected()!,pair.Growth));
            await realms.SwitchAsync(false,default);
            Assert(!File.Exists(pair.Connection) && File.ReadAllBytes(pair.Live).SequenceEqual(pair.Original));
        });
        await test("切服：成长服期间阻止基础更新和改写正式服设置", async () =>
        {
            using var pair = new Pair();
            await pair.Configure();
            await pair.Switch();
            using var http = new HttpClient();
            var engine = new UpdateEngine(http,new(),pair.Root,() => false);
            await Reject(() => { engine.Recover(); return Task.CompletedTask; });
            await Reject(() => { ConnectionSettingsStore.SavePlayerSettings(Path.Combine(pair.Root,"launcher.settings.json"),
                new() { InstallDirectory = pair.Root, ServerHost = "localhost" }, () => false); return Task.CompletedTask; });
            Assert(RealmStore.Matches(pair.Growth,pair.Realms.Selected()!));
            await pair.Switch(false);
            engine.Recover();
            pair.CheckOriginal();
        });
    }
}
