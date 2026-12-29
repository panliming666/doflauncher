using DOFLauncher.Core;

namespace DOFLauncher;

// Resolve once per process from its own installation. No copying, probing
// arbitrary executables, or mixing a partial bundle with another version.
public static class PortableAccess
{
    public static string? BundledRoot(string packageRoot)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageRoot));
        foreach (string relative in new[] { "单机通信", "Runtime/单机通信", "服务端/单机通信" })
        {
            string bridge = PathPolicy.Resolve(root, relative, true);
            string parent = Path.GetDirectoryName(bridge)!;
            string runtime = PathPolicy.Resolve(parent, "运行库", true);
            if (Directory.Exists(bridge) || File.Exists(bridge) || Directory.Exists(runtime) || File.Exists(runtime)) return parent;
        }
        return null;
    }

    public static string ComponentRoot(string packageRoot, string clientRoot) =>
        BundledRoot(packageRoot) ?? PathPolicy.Resolve(clientRoot, "服务端", true);

    public static string ResolveInstallDirectory(string directory, string baseDirectory)
    {
        string root = Path.GetFullPath(directory, baseDirectory);
        if (directory != "." || File.Exists(Path.Combine(root,"客户端","DNF.exe"))) return root;
        var parent = Directory.GetParent(Path.TrimEndingDirectorySeparator(root));
        if (parent != null && File.Exists(PathPolicy.Resolve(parent.FullName,"客户端/DNF.exe",true)))
            return parent.FullName;
        return root;
    }

    public static bool IsAdjacent(string packageRoot, string clientRoot) =>
        string.Equals(Directory.GetParent(Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageRoot)))?.FullName,
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(clientRoot)), StringComparison.OrdinalIgnoreCase);

    public static void ValidateBundle(string packageRoot, string root)
    {
        if (BundledRoot(packageRoot) != null)
            new RemoteHost.RemoteLaunchPaths(root, packageRoot).Validate(requireEndpoint:false);
    }
}
