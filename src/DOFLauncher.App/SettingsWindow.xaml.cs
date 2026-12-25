using CN100.Transport;
using DOFLauncher.Core;
using Microsoft.Win32;
using System.Windows;

namespace DOFLauncher;
public partial class SettingsWindow : Window
{
    readonly LauncherSettings original;
    readonly string settingsFile;
    RemoteEndpoint? endpoint;
    string keyPem;
    string loadedRoot = "";
    bool imported;
    public LauncherSettings? Result { get; private set; }

    public SettingsWindow(LauncherSettings settings, string root, string settingsFile)
    {
        InitializeComponent(); original = settings; this.settingsFile = settingsFile; keyPem = settings.UpdatePublicKeyPem;
        DirectoryBox.Text = root; UpdateUrlBox.Text = settings.ManifestUrl;
        KeyStatus.Text = keyPem.Length > 0 ? "已配置更新公钥" : "更新公钥尚未配置";
        LoadConnection(root);
    }

    void LoadConnection(string root)
    {
        endpoint = null; imported = false; loadedRoot = root;
        try
        {
            string file = PathPolicy.Resolve(root, original.EndpointPath, true);
            if (File.Exists(file)) endpoint = ConnectionSettingsStore.ParseConnection(File.ReadAllBytes(file));
            ShowConnection();
        }
        catch (Exception ex) { HostBox.Text = ""; PortBox.Text = "18443"; ConnectionStatus.Text = "原连接配置需要重新导入：" + ex.Message; }
    }

    void ShowConnection()
    {
        HostBox.Text = endpoint?.Host ?? ""; PortBox.Text = (endpoint?.Port ?? 18443).ToString(System.Globalization.CultureInfo.InvariantCulture);
        ConnectionStatus.Text = endpoint == null ? "首次连接请导入服务端生成的 connection.json，或已有 remote100.json。" : imported ? "连接身份已导入，将在保存时写入当前客户端。" : "已读取此客户端的连接身份。";
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "选择100CN根目录或其中的客户端文件夹" };
        if (Directory.Exists(DirectoryBox.Text)) picker.InitialDirectory = DirectoryBox.Text;
        if (picker.ShowDialog(this) != true) return;
        try { DirectoryBox.Text = ConnectionSettingsStore.NormalizeInstallRoot(picker.FolderName, AppContext.BaseDirectory); LoadConnection(DirectoryBox.Text); ErrorText.Text = ""; }
        catch (Exception ex) { ErrorText.Text = ex.Message; }
    }

    void Directory_LostFocus(object sender, RoutedEventArgs e)
    {
        try
        {
            string root = ConnectionSettingsStore.NormalizeInstallRoot(DirectoryBox.Text.Trim(), AppContext.BaseDirectory);
            DirectoryBox.Text = root;
            if (!root.Equals(loadedRoot, StringComparison.OrdinalIgnoreCase) && !imported) LoadConnection(root);
        }
        catch { /* Show a focused validation message on save; do not discard typed input. */ }
    }

    void ImportConnection_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "导入服务器连接文件", Filter = "连接文件|*.json|全部文件|*.*", CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        try { endpoint = ConnectionSettingsStore.ParseConnection(File.ReadAllBytes(picker.FileName)); imported = true; ShowConnection(); ErrorText.Text = ""; }
        catch (Exception ex) { ErrorText.Text = "无法导入连接文件：" + ex.Message; }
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
            string host = HostBox.Text.Trim();
            if (endpoint == null && host.Length > 0) throw new InvalidDataException("首次配置服务器时，请先导入连接文件，补齐证书与资源身份。");
            RemoteEndpoint? nextEndpoint = null;
            if (endpoint != null)
            {
                if (!int.TryParse(PortBox.Text.Trim(), out int port)) throw new InvalidDataException("服务器端口应为1—65535之间的整数。");
                nextEndpoint = new() { Host = host, Port = port, CertificateSha256 = endpoint.CertificateSha256, PvfSha256 = endpoint.PvfSha256 };
                nextEndpoint.Validate();
            }
            var next = original with { InstallDirectory = root, ManifestUrl = UpdateUrlBox.Text.Trim(), UpdatePublicKeyPem = keyPem, DevelopmentLoopbackHttp = false };
            ConnectionSettingsStore.Save(settingsFile, next, nextEndpoint, () => GameAdapter.IsGameRunning(root));
            Result = next; DialogResult = true;
        }
        catch (Exception ex) { ErrorText.Text = ex.Message; }
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
