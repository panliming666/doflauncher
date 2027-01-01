using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DOFLauncher.Core;

namespace DOFLauncher;

public partial class MainWindow
{
    void AccountPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Height < 490;
        LoginGrid.Margin = new Thickness(22, compact ? 14 : 24, 22, compact ? 12 : 24);
        AccountBox.Padding = PasswordBox.Padding = new Thickness(12, compact ? 6 : 11, 12, compact ? 6 : 11);
        RegisterButton.Padding = new Thickness(0, compact ? 6 : 12, 0, compact ? 6 : 12);
        StatusPanel.Margin = new Thickness(0, compact ? 3 : 12, 0, compact ? 4 : 12);
        StatusPanel.Padding = new Thickness(9, compact ? 4 : 10, 9, compact ? 4 : 10);
    }

    void ShowRealm(bool useGrowth)
    {
        growth = useGrowth;
        static void Mark(Button button, bool selected)
        {
            button.Background = new SolidColorBrush(selected ? Color.FromRgb(213,242,132) : Color.FromRgb(31,45,55));
            button.Foreground = new SolidColorBrush(selected ? Color.FromRgb(28,41,30) : Color.FromRgb(179,198,207));
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
        Mark(OfficialButton, !growth);
        Mark(GrowthButton, growth);
        RealmHint.Text = growth ? "86 级封顶 · 独立账号和角色" :
            realms.Configured ? "100 级 · 原账号与角色" : "首次选成长服时导入连接文件和 PVF";
        VersionText.Text = growth ? "86 成长服" : "100 正式服";
        CheckButton.Content = growth || settings.ManifestUrl.Length == 0 ? "重新检查" : "检查更新";
        ImportRealmButton.ToolTip = growth ? "切回正式服后可更新成长服资料" : "导入或更新成长服连接文件和 PVF";
    }

    async Task Reload(CancellationToken ct, bool restoreAccount = false, bool force = false)
    {
        ready = false;
        plan = null;
        if (realms.Pending)
        {
            UpdateTitle.Text = "正在恢复上次切换";
            await realms.RecoverAsync();
        }
        bool changed = growth != realms.IsGrowth;
        ShowRealm(realms.IsGrowth);
        if (!preview && (restoreAccount || changed))
        {
            PasswordBox.Clear();
            AccountBox.Clear();
            RememberAccount.IsChecked = false;
            if (File.Exists(PreferencesPath))
            {
                AccountBox.Text = JsonFiles.Read<Preferences>(PreferencesPath).Account;
                RememberAccount.IsChecked = AccountBox.Text.Length > 0;
            }
        }
        game = new(settings, root, growth: realms.Selected());
        if (!growth)
        {
            engine.Recover();
            if (settings.ManifestUrl.Length > 0) { await Check(ct, force); return; }
        }
        LocalOnly();
    }

    async void Official_Click(object sender, RoutedEventArgs e) => await SelectRealm(false);
    async void Growth_Click(object sender, RoutedEventArgs e) => await SelectRealm(true);
    async void ImportRealm_Click(object sender, RoutedEventArgs e) => await SelectRealm(true, true);

    async Task SelectRealm(bool next, bool import = false)
    {
        if (busy || realms == null) return;
        await Run(async ct =>
        {
            if (realms.Pending || growth != realms.IsGrowth)
            {
                await Reload(ct, restoreAccount:true);
                StatusText.Text = "已重新读取当前区服，请核对后再操作。";
                return;
            }
            if (next && (import || !realms.Configured))
            {
                if (!File.Exists(Path.Combine(root,"客户端","DNF.exe")))
                    throw new InvalidOperationException("请先从左下角设置选择现有 100 客户端。");
                var picker = new OpenFileDialog { Title = "选择 86 成长服的 remote100.json", Filter = "区服连接文件|*.json" };
                if (picker.ShowDialog(this) != true) return;
                var endpoint = RealmStore.ReadConnection(picker.FileName);
                var pvf = new OpenFileDialog { Title = "选择 86 成长服的配套 PVF", Filter = "游戏资源包|*.pvf" };
                if (pvf.ShowDialog(this) != true) return;
                string prompt = $"86 成长服  ·  {endpoint.Host}:{endpoint.Port}\n证书 SHA256\n{endpoint.CertificateSha256}\n\n资源文件  ·  {pvf.SafeFileName}\n\n仅导入可信的服务端资料。切换会保留原文件，切回 100 正式服时恢复。现在导入并切换？";
                if (MessageBox.Show(this, prompt, "核对成长服资料", MessageBoxButton.OKCancel,
                    MessageBoxImage.Information, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                UpdateTitle.Text = "正在校验成长服 PVF";
                await realms.ImportAsync(endpoint, pvf.FileName, ct);
            }
            if (next == growth) { await Reload(ct); return; }
            PasswordBox.Clear();
            UpdateTitle.Text = next ? "正在切换至 86 成长服" : "正在恢复 100 正式服";
            UpdateDetail.Text = "正在检查资源与连接配置";
            UpdateBar.IsIndeterminate = true;
            try
            {
                await realms.SwitchAsync(next, ct);
                await Reload(ct, restoreAccount:true);
            }
            finally
            {
                UpdateBar.IsIndeterminate = false;
                if (realms.Pending || growth != realms.IsGrowth) { ready = false; plan = null; }
            }
        });
    }
}
