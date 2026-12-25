using DOFLauncher.Core;

namespace DOFLauncher;

// The existing 100CN host resolves its workspace relative to its own executable.
// Materialize complete, missing component directories beside the chosen client;
// never replace an existing installation or create filesystem links.
public static class PortableAccess
{
    static readonly (string Directory, string[] Required)[] Components =
    [
        ("100CN典藏启动器", ["100CN启动器.exe", "100CN启动器.dll", "100CN启动器.deps.json", "100CN启动器.runtimeconfig.json", "coreclr.dll"]),
        ("单机通信", ["DnfBridge.exe", "DnfBridge.dll", "DnfBridge.deps.json", "DnfBridge.runtimeconfig.json", "coreclr.dll"]),
        ("运行库", ["LICENSE.txt", "ThirdPartyNotices.txt"])
    ];

    public static void EnsureInstalled(string packageRoot, string clientRoot)
    {
        packageRoot = Path.GetFullPath(packageRoot); clientRoot = Path.GetFullPath(clientRoot);
        if (packageRoot.TrimEnd(Path.DirectorySeparatorChar).Equals(clientRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return;
        string bundled = PathPolicy.Resolve(packageRoot, "服务端", true);
        if (!Directory.Exists(bundled)) return; // Generic release: existing installation required as before.
        string destination = PathPolicy.Resolve(clientRoot, "服务端", true);
        foreach (var component in Components)
        {
            string source = PathPolicy.Resolve(bundled, component.Directory, true);
            Validate(source, component.Required, "登录器包缺少接入组件");
            string target = PathPolicy.Resolve(destination, component.Directory, true);
            if (Directory.Exists(target)) Validate(target, component.Required, "已有接入组件不完整；为避免覆盖现有文件，请先备份或修复");
            else if (File.Exists(target)) throw new IOException("接入组件目录被同名文件占用：" + target);
        }
        Directory.CreateDirectory(destination);
        foreach (var component in Components)
        {
            string target = PathPolicy.Resolve(destination, component.Directory, true);
            if (Directory.Exists(target)) continue;
            string temp = Path.Combine(destination, ".doflauncher-access-" + Guid.NewGuid().ToString("N"));
            try
            {
                CopyTree(PathPolicy.Resolve(bundled, component.Directory, true), temp);
                Validate(temp, component.Required, "接入组件复制不完整");
                Directory.Move(temp, target); // atomic rename; fails instead of overwriting if target appeared
            }
            finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
        }
    }

    static void Validate(string root, IEnumerable<string> required, string message)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(message + "：" + root);
        foreach (string name in required)
            if (!File.Exists(PathPolicy.Resolve(root, name, true))) throw new FileNotFoundException(message + "：" + name);
    }

    static void CopyTree(string source, string target)
    {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("接入组件中存在目录链接，拒绝复制。");
        Directory.CreateDirectory(target);
        foreach (string file in Directory.EnumerateFiles(source))
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("接入组件中存在文件链接，拒绝复制。");
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), false);
        }
        foreach (string directory in Directory.EnumerateDirectories(source)) CopyTree(directory, Path.Combine(target, Path.GetFileName(directory)));
    }
}
