namespace DOFLauncher.Core;

public static class PathPolicy
{
    static readonly HashSet<string> PrivateNames = new(StringComparer.OrdinalIgnoreCase) {
        "NpkIndex.etc", "launcher.settings.json", "connection.json", "remote100.json", "key.txt", "keyboard.xml", "dnf.cfg", "dnf.toml", "account.dat", "accounts.json", "launcher-start.lock", "privatekey.pem", "initial-access.json", ".env"
    };
    static readonly HashSet<string> PrivateDirectories = new(StringComparer.OrdinalIgnoreCase) {
        "登录器", ".git", ".ops", ".doflauncher", "screenshots", "screenshot", "capture", "logs", "savedgames", "save", "userdata", "bin", "obj"
    };
    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\\') || path.StartsWith('/') || path.Length > 240) throw new InvalidDataException("更新文件路径无效。");
        string[] parts = path.Split('/');
        foreach (string part in parts)
        {
            string stem = part.Split('.')[0].ToUpperInvariant();
            if (part is "" or "." or ".." || part.EndsWith(' ') || part.EndsWith('.') || part.Any(c => c < 32 || "<>:\"|?*".Contains(c)) ||
                stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsAsciiDigit(stem[3])))
                throw new InvalidDataException("更新包包含不受支持的文件名。");
        }
        return path;
    }
    public static bool IsProtected(string path)
    {
        Normalize(path);
        var parts = path.Split('/'); string name = parts[^1];
        return parts.Any(PrivateDirectories.Contains) || PrivateNames.Contains(name) || name.StartsWith("DOFLauncher", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".pem", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) || name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".key", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".db", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase);
    }
    public static string Resolve(string root, string relative, bool allowInternal = false)
    {
        Normalize(relative);
        if (!allowInternal && IsProtected(relative)) throw new InvalidDataException("更新请求涉及个人配置或保留文件。");
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string result = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!result.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("文件超出游戏目录。");
        string? cursor = result;
        while (cursor != null && cursor.Length >= fullRoot.Length - 1)
        {
            if ((File.Exists(cursor) || Directory.Exists(cursor)) && (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("更新目录中存在链接，请改用实际目录。");
            cursor = Path.GetDirectoryName(cursor);
        }
        return result;
    }
}
