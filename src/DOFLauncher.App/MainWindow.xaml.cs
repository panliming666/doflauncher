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
    UpdatePlan? plan; CancellationTokenSource? operation; bool ready, busy; readonly bool preview;
    public MainWindow(bool preview = false)
    {
        this.preview = preview || Environment.GetCommandLineArgs().Contains("--render");
        InitializeComponent();
        try
        {
            settings = File.Exists(settingsPath) ? JsonFiles.Read<LauncherSettings>(settingsPath) : new(); Title = settings.Title;
            Configure();
            if (File.Exists(preferences)) { var p = JsonFiles.Read<Preferences>(preferences); AccountBox.Text = p.Account; RememberAccount.IsChecked = p.Account.Length > 0; }
        }
        catch (Exception e) { StatusText.Text = e.Message; StartButton.IsEnabled = false; }
        Loaded += async (_, _) => { if (!this.preview && engine != null) await Run(async ct => { engine.Recover(); if (settings.ManifestUrl.Length > 0) await Check(ct); else LocalOnly(); }); };
        Closed += (_, _) => { operation?.Cancel(); http.Dispose(); };
        Closing += (_, e) => { if (busy) { e.Cancel = true; StatusText.Text = "请先暂停当前操作，再关闭登录器。"; } };
    }
    void Configure()
    {
        root = Path.GetFullPath(settings.InstallDirectory, AppContext.BaseDirectory); engine = new(http, settings, root, () => GameAdapter.IsGameRunning(root)); game = new(settings, root);
        VersionText.Text = "客户端 · " + engine.State.Version; ready = false; plan = null;
    }
    void LocalOnly()
    {
        bool filesFound = File.Exists(PathPolicy.Resolve(root, settings.GamePath)) && File.Exists(PathPolicy.Resolve(root, settings.HostPath));
        ready = filesFound && ConnectionReady();
        UpdateTitle.Text = ready ? "本地客户端已找到" : filesFound ? "请设置服务器" : "请选择游戏目录";
        UpdateDetail.Text = ready ? "尚未配置在线更新源，本次沿用现有客户端。" : filesFound ? "设置 → 填写服务器IP；连接资料由维护者预置。" : "设置 → 选择配套客户端的 DNF.exe，便携包自动准备缺失的启动组件。";
    }
    bool ConnectionReady()
    {
        try { _ = game.Endpoint(); return true; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException) { StatusText.Text = ex.Message; return false; }
    }
    async Task Run(Func<CancellationToken, Task> action)
    {
        if (busy) return; busy = true; operation = new(); RefreshButtons();
        try { await action(operation.Token); }
        catch (OperationCanceledException) { UpdateTitle.Text = "操作已暂停"; UpdateDetail.Text = "已下载的更新文件将保留，下次可继续。"; }
        catch (Exception e) { StatusText.Text = e.Message; UpdateTitle.Text = "暂未完成"; UpdateDetail.Text = e.Message; }
        finally { busy = false; operation.Dispose(); operation = null; RefreshButtons(); }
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
        StatusText.Text = "正在验证账号并启动游戏，首次加载请耐心等待。";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMinutes(10));
        StatusText.Text = await game.LaunchAsync(account, password, timeout.Token); PasswordBox.Clear();
        ServiceStatus.Text = "游戏已启动";
    });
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
        try { settings = dialog.Result; Configure(); await Run(async ct => { engine.Recover(); if (settings.ManifestUrl.Length > 0) await Check(ct); else LocalOnly(); }); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }
    void Community_Click(object sender, RoutedEventArgs e)
    {
        if (Uri.TryCreate(settings.CommunityUrl, UriKind.Absolute, out var url) && url.Scheme == "https") Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        else StatusText.Text = "发布者暂未配置冒险者社区地址。";
    }
    void Cancel_Click(object sender, RoutedEventArgs e) => operation?.Cancel();
    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object sender, RoutedEventArgs e) { if (busy) StatusText.Text = "请先暂停当前操作，再关闭登录器。"; else Close(); }
    void Window_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Escape && busy) operation?.Cancel(); }
    void AccountPanel_SizeChanged(object sender, SizeChangedEventArgs e) { if (AccountLogo != null) AccountLogo.Visibility = e.NewSize.Height < 480 ? Visibility.Collapsed : Visibility.Visible; }
    static string FormatBytes(long b) => b >= 1024L * 1024 * 1024 ? $"{b / (1024.0 * 1024 * 1024):F2} GB" : $"{b / (1024.0 * 1024):F1} MB";
    sealed record Preferences(string Account);
}

