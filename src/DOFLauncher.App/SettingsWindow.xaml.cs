using CN100.Transport;
using DOFLauncher.Core;
using Microsoft.Win32;
using System.Windows;

namespace DOFLauncher;
public partial class SettingsWindow : Window
{
    readonly LauncherSettings original;
    readonly string settingsFile;
    string keyPem;
    string loadedRoot = "";
    public LauncherSettings? Result { get; private set; }

    public SettingsWindow(LauncherSettings settings, string root, string settingsFile)
    {
        InitializeComponent(); original = settings; this.settingsFile = settingsFile; keyPem = settings.UpdatePublicKeyPem;
        DirectoryBox.Text = root; UpdateUrlBox.Text = settings.ManifestUrl;
        KeyStatus.Text = keyPem.Length > 0 ? "已配置更新公钥" : "更新公钥尚未配置";
        ShowConnection(root);
    }

    void ShowConnection(string root)
    {
        loadedRoot = root;
        HostBox.Text = original.ServerHost;
        try
        {
            string path = PathPolicy.Resolve(root, original.EndpointPath, true);
            RemoteEndpoint? existing = File.Exists(path) ? ConnectionSettingsStore.ParseConnection(File.ReadAllBytes(path)) : null;
            if (HostBox.Text.Length == 0 && existing != null) HostBox.Text = existing.Host;
            if (original.ServerPreset != null)
            {
                original.ServerPreset.Validate();
                ConnectionStatus.Text = "服务器资料已预置，填写IP后保存即可，无需导入文件。";
            }
            else if (existing != null) ConnectionStatus.Text = "已自动识别此客户端的连接资料，填写IP后保存即可。";
            else ConnectionStatus.Text = "当前通用发行包尚未绑定服务器。可以先保存IP；维护者完成绑定后，玩家无需导入文件。";
        }
        catch (Exception ex) { ConnectionStatus.Text = ex.Message; }
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "选择100CN根目录或其中的客户端文件夹" };
        if (Directory.Exists(DirectoryBox.Text)) picker.InitialDirectory = DirectoryBox.Text;
        if (picker.ShowDialog(this) != true) return;
        try { DirectoryBox.Text = ConnectionSettingsStore.NormalizeInstallRoot(picker.FolderName, AppContext.BaseDirectory); ShowConnection(DirectoryBox.Text); ErrorText.Text = ""; }
        catch (Exception ex) { ErrorText.Text = ex.Message; }
    }

    void Directory_LostFocus(object sender, RoutedEventArgs e)
    {
        try
        {
            string root = ConnectionSettingsStore.NormalizeInstallRoot(DirectoryBox.Text.Trim(), AppContext.BaseDirectory);
            DirectoryBox.Text = root;
            if (!root.Equals(loadedRoot, StringComparison.OrdinalIgnoreCase)) ShowConnection(root);
        }
        catch { }
    }

    void ImportKey_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "选择发布公钥 update.public.pem", Filter = "PEM公钥|*.pem|全部文件|*.*", CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        try { keyPem = ConnectionSettingsStore.ValidatePublicKey(File.ReadAllText(picker.FileName)); KeyStatus.Text = "更新公钥已导入，保存后生效"; ErrorText.Text = ""; }
        catch (Exception ex) { ErrorText.Text = "无法导入更新公钥：" + ex.Message; }
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string root = ConnectionSettingsStore.NormalizeInstallRoot(DirectoryBox.Text.Trim(), AppContext.BaseDirectory);
            var next = original with { InstallDirectory = root, ServerHost = HostBox.Text.Trim(), ManifestUrl = UpdateUrlBox.Text.Trim(), UpdatePublicKeyPem = keyPem, DevelopmentLoopbackHttp = false };
            Result = ConnectionSettingsStore.SavePlayerSettings(settingsFile, next, () => GameAdapter.IsGameRunning(root));
            DialogResult = true;
        }
        catch (Exception ex) { ErrorText.Text = ex.Message; }
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
