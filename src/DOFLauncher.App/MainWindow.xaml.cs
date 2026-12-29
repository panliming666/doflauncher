using DOFLauncher.Core;
using Microsoft.Win32;
using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace DOFLauncher;
public partial class MainWindow : Window
{
    readonly string settingsPath = Path.Combine(AppContext.BaseDirectory, "launcher.settings.json");
    readonly string preferences = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DOFLauncher", "preferences.json");
    readonly HttpClient http = UpdateEngine.CreateHttpClient();
    LauncherSettings settings = new(); UpdateEngine engine = null!; GameAdapter game = null!; string root = "";
    readonly CancellationTokenSource lifetime = new();
    bool launching, handedOff;
    int traceVersion;
    UpdatePlan? plan; CancellationTokenSource? operation; bool ready, busy; readonly bool preview;
    public MainWindow(bool preview = false)
    {
        this.preview = preview || Environment.GetCommandLineArgs().Contains("--render");
        InitializeComponent();
        try
        {
            settings = File.Exists(settingsPath) ? JsonFiles.Read<LauncherSettings>(settingsPath) : new(); Title = settings.Title;
            Configure();
            if (this.preview)
            {
                NewsHeadline.Text = "当前游戏目录";
                NewsBody.Text = @"D:\Games\100CN\客户端";
                UpdateTitle.Text = "本地客户端已找到";
                UpdateDetail.Text = "独立依赖 · 登录器直接使用自己的运行组件";
                StatusText.Text = "组件已就绪，登录后将显示资源加载和频道连接进度。";
            }
            if (!this.preview && File.Exists(preferences)) { var p = JsonFiles.Read<Preferences>(preferences); AccountBox.Text = p.Account; RememberAccount.IsChecked = p.Account.Length > 0; }
        }
        catch (Exception e) { StatusText.Text = e.Message; StartButton.IsEnabled = false; }
        Loaded += async (_, _) => { if (!this.preview && engine != null) await Run(async ct => { engine.Recover(); if (settings.ManifestUrl.Length > 0) await Check(ct); else LocalOnly(); }); };
        Closed += (_, _) => { lifetime.Cancel(); operation?.Cancel(); http.Dispose(); };
        Closing += (_, e) => { if (busy) { e.Cancel = true; StatusText.Text = launching ? "正在启动游戏，请等待本次启动完成。" : "请先暂停当前操作，再关闭登录器。"; } };
    }
    void Configure()
    {
        root = PortableAccess.ResolveInstallDirectory(settings.InstallDirectory, AppContext.BaseDirectory); engine = new(http, settings, root, () => GameAdapter.IsGameRunning(root)); game = new(settings, root);
        CommunityButton.Visibility = string.IsNullOrEmpty(settings.CommunityUrl) ? Visibility.Collapsed : Visibility.Visible;
        CheckButton.Content = settings.ManifestUrl.Length == 0 ? "重新检查" : "检查更新";
        VersionText.Text = settings.ManifestUrl.Length == 0 ? "100CN" : "客户端 · " + engine.State.Version; ready = false; plan = null;
    }
    void LocalOnly()
    {
        ready = false;
        bool filesFound = File.Exists(PathPolicy.Resolve(root, settings.GamePath));
        var paths = new RemoteHost.RemoteLaunchPaths(root);
        NewsHeadline.Text = filesFound ? "当前游戏目录" : "选择游戏客户端";
        NewsBody.Text = filesFound ? paths.Client : "打开设置，选择游戏文件夹中的 DNF.exe。登录器与游戏可分别存放。";
        NewsBody.ToolTip = filesFound ? paths.Game : null;
        if (!filesFound)
        {
            ServiceStatus.Text = "100CN · 待选择客户端";
            StatusText.Text = "请打开左下角设置，选择游戏中的 DNF.exe。";
        }
        if (filesFound)
        {
            if (!GameAdapter.HasBridge(root)) throw new FileNotFoundException("缺少 DnfBridge.exe。请检查登录器 Runtime 下的单机通信目录，或使用配套的旧版组件。");
            paths.Validate(requireEndpoint:false);
        }
        ready = filesFound && ConnectionReady();
        if (ready)
        {
            ServiceStatus.Text = "100CN · 本机检查通过";
            StatusText.Text = "组件已就绪，登录后将显示资源加载和频道连接进度。";
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(184,213,124));
        }
        UpdateTitle.Text = ready ? "本地客户端已找到" : filesFound ? "请设置服务器" : "请选择游戏目录";
        UpdateDetail.Text = ready ? (paths.UsesBundledBridge ? "独立依赖 · 登录器直接使用自己的运行组件" : "兼容模式 · 使用原客户端组件") : filesFound ? "设置 → 填写服务器IP；连接资料由维护者预置。" : "选择客户端的 DNF.exe，并确认登录器中的单机通信组件完整。";
    }
    bool ConnectionReady()
    {
        try { _ = game.Endpoint(); return true; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException) { StatusText.Text = ex.Message; return false; }
    }
    async Task Run(Func<CancellationToken, Task> action)
    {
        if (busy) return; traceVersion++; busy = true; operation = new(); RefreshButtons();
        try { await action(operation.Token); }
        catch (OperationCanceledException) { UpdateTitle.Text = "操作已暂停"; UpdateDetail.Text = "已下载的更新文件将保留，下次可继续。"; }
        catch (Exception e) { StatusText.Text = e.Message; UpdateTitle.Text = "暂未完成"; UpdateDetail.Text = e.Message; }
        finally { launching = handedOff = false; busy = false; operation.Dispose(); operation = null; RefreshButtons(); }
    }
    IProgress<UpdateProgress> Progress() => new Progress<UpdateProgress>(p => { UpdateTitle.Text = p.Phase; UpdateDetail.Text = p.Detail; UpdateBar.Value = p.Percent; });
    async Task Check(CancellationToken ct, bool forceVerify = false)
    {
        ready = false; plan = null; plan = await engine.CheckAsync(Progress(), ct, forceVerify);
        NewsHeadline.Text = plan.Manifest.Headline; NewsBody.Text = plan.Manifest.Notes.Length > 0 ? string.Join("  ·  ", plan.Manifest.Notes.Take(3)) : "此版本暂无额外更新说明。";
        if (plan.HasChanges)
        {
            UpdateTitle.Text = "发现更新 · " + plan.Manifest.Version;
            UpdateDetail.Text = $"{plan.Changed.Count}个文件 · {FormatBytes(plan.DownloadBytes)} · 点击右侧按钮下载更新";
        }
        else
        {
            await engine.ApplyAsync(plan, Progress(), ct); ready = ConnectionReady();
            UpdateTitle.Text = ready ? "客户端已就绪" : "请设置服务器"; UpdateDetail.Text = ready ? "已完成文件校验，准备开始今天的冒险。" : "文件校验已完成，请在设置中填写服务器IP。"; UpdateBar.Value = 100;
        }
        VersionText.Text = "客户端 · " + engine.State.Version;
        ServiceStatus.Text = "更新源已验证 · " + settings.Channel; StatusDot.Fill = new SolidColorBrush(Color.FromRgb(184, 213, 124));
    }
    void RefreshButtons()
    {
        CheckButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible; CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        StartButton.IsEnabled = !busy && (ready || plan?.HasChanges == true); RegisterButton.IsEnabled = !busy; RepairButton.IsEnabled = !busy;
        StartLabel.Text = plan?.HasChanges == true && !ready ? "更新客户端" : "开始游戏";
        StartHint.Text = plan?.HasChanges == true && !ready ? "UPDATE & GET READY" : "START YOUR ADVENTURE";
    }
    async void Start_Click(object sender, RoutedEventArgs e) => await Run(async ct => {
        if (plan?.HasChanges == true && !ready)
        {
            await engine.ApplyAsync(plan, Progress(), ct); plan = null; await Check(ct); return;
        }
        if (!ready) throw new InvalidOperationException("请先完成客户端校验。");
        string account = AccountBox.Text.Trim(), password = PasswordBox.Password; GameAdapter.ValidateCredentials(account, password);
        JsonFiles.Write(preferences, new Preferences(RememberAccount.IsChecked == true ? account : ""));
        launching = true;
        var timer = Stopwatch.StartNew();
        var start = DateTime.UtcNow;
        long offset = StartupTrace.BrokerLength(root);
        int pid = 0;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        UpdateBar.Value = 0;
        UpdateBar.IsIndeterminate = true;
        UpdateDetail.Text = "仅使用本次选中的客户端 · " + root;
        ServiceStatus.Text = "正在启动";
        try
        {
            StatusText.Text = await game.LaunchAsync(account, password, timeout.Token, stage =>
            {
                if (stage == "启动本机运行组件")
                {
                    handedOff = true;
                    CancelButton.Visibility = Visibility.Collapsed;
                }
                UpdateTitle.Text = stage;
                StatusText.Text = $"{stage} · {timer.Elapsed.TotalSeconds:F1} 秒";
            }, id => pid = id);
            ServiceStatus.Text = "游戏窗口已启动";
            UpdateTitle.Text = "游戏正在加载";
            if (pid != 0) _ = ObserveStartup(root, pid, start, offset, timer, traceVersion, lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            ServiceStatus.Text = "启动已中止";
            throw new InvalidOperationException(ct.IsCancellationRequested ? "启动已取消。" : "启动超时，请检查游戏窗口和网络连接。");
        }
        catch { ServiceStatus.Text = "启动未完成"; throw; }
        finally { UpdateBar.IsIndeterminate = false; PasswordBox.Clear(); }
    });
    async Task ObserveStartup(string folder, int pid, DateTime start, long offset, Stopwatch timer, int version, CancellationToken ct)
    {
        // A running game never depends on this UI observer. A missing trace or a
        // closed launcher simply ends the display, leaving the connection alone.
        var trace = new StartupTrace(folder, pid, start, offset);
        string[] labels = ["正在初始化游戏", "读取图像资源", "初始化图像包第二阶段", "加载游戏脚本",
            "加载音效与音乐", "初始化游戏界面", "正在获取频道列表", "已连接频道", "客户端正在准备进入游戏", "已连接游戏服务"];
        try
        {
            using var gameProcess = Process.GetProcessById(pid);
            while (!ct.IsCancellationRequested && version == traceVersion)
            {
                if (gameProcess.HasExited)
                {
                    ServiceStatus.Text = "游戏已退出";
                    UpdateTitle.Text = "游戏窗口已关闭";
                    UpdateDetail.Text = "尚未观察到游戏连接，可检查客户端日志。";
                    StatusText.Text = "请确认游戏状态后再尝试启动。";
                    return;
                }
                var stage = await Task.Run(trace.Poll,ct);
                if (ct.IsCancellationRequested || version != traceVersion) return;
                UpdateTitle.Text = labels[(int)stage];
                StatusText.Text = $"{UpdateTitle.Text} · {timer.Elapsed.TotalSeconds:F1} 秒";
                UpdateDetail.Text = stage == BootStage.Game ? "已建立游戏连接，选角及进入城镇以游戏画面为准。" :
                    "游戏正在运行，可切换到游戏窗口。";
                if (stage == BootStage.Game) { ServiceStatus.Text = "游戏已连接"; UpdateBar.Value = 100; return; }
                if (timer.Elapsed.TotalSeconds >= 120)
                {
                    UpdateDetail.Text = "未检测到后续加载记录，请查看游戏窗口。";
                    return;
                }
                await Task.Delay(450,ct);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception || StartupTrace.Missing(ex)) { }
    }
    async void Check_Click(object sender, RoutedEventArgs e) => await Run(async ct => { if (settings.ManifestUrl.Length == 0) LocalOnly(); else await Check(ct); });
    async void Repair_Click(object sender, RoutedEventArgs e) => await Run(async ct => { engine.Recover(); if (settings.ManifestUrl.Length > 0) await Check(ct, true); else LocalOnly(); });
    async void Register_Click(object sender, RoutedEventArgs e) => await Run(async ct => {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(25));
        StatusText.Text = await game.RegisterAsync(AccountBox.Text.Trim(), PasswordBox.Password, timeout.Token); PasswordBox.Clear();
    });
    async void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var dialog = new SettingsWindow(settings, root, settingsPath) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result == null) return;
        traceVersion++;
        try { settings = dialog.Result; Configure(); await Run(async ct => { engine.Recover(); if (settings.ManifestUrl.Length > 0) await Check(ct); else LocalOnly(); }); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }
    void Community_Click(object sender, RoutedEventArgs e)
    {
        if (Uri.TryCreate(settings.CommunityUrl, UriKind.Absolute, out var url) && url.Scheme == "https") Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        else StatusText.Text = "发布者暂未配置冒险者社区地址。";
    }
    void Cancel_Click(object sender, RoutedEventArgs e) { if (!handedOff) operation?.Cancel(); }
    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object sender, RoutedEventArgs e) { if (busy) StatusText.Text = launching ? "正在启动游戏，请等待本次启动完成。" : "请先暂停当前操作，再关闭登录器。"; else Close(); }
    void Window_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Escape && busy && !handedOff) operation?.Cancel(); }
    void AccountPanel_SizeChanged(object sender, SizeChangedEventArgs e) { if (AccountLogo != null) AccountLogo.Visibility = e.NewSize.Height < 480 ? Visibility.Collapsed : Visibility.Visible; }
    static string FormatBytes(long b) => b >= 1024L * 1024 * 1024 ? $"{b / (1024.0 * 1024 * 1024):F2} GB" : $"{b / (1024.0 * 1024):F1} MB";
    sealed record Preferences(string Account);
}

