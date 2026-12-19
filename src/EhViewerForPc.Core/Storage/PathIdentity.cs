namespace EhViewerForPc.Core.Storage;

public static class PathIdentity
{
    public static StringComparer Comparer { get; } = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    public static StringComparison Comparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    /// <summary>只校验完整目录名，不访问磁盘。尚未创建的父目录也必须检查其后的每个分段。</summary>
    public static bool HasValidDirectorySyntax(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        string? root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root)) return false;
        if (OperatingSystem.IsWindows() && root.StartsWith(@"\\", StringComparison.Ordinal))
        {
            if (root.StartsWith(@"\\.\", StringComparison.Ordinal)) return false;
            bool extended = root.StartsWith(@"\\?\", StringComparison.Ordinal);
            if (!extended || root.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                var share = root[(extended ? 8 : 2)..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
                if (share.Length != 2 || !IsValidDirectoryPart(share[0]) || !IsValidDirectoryPart(share[1])) return false;
            }
        }

        foreach (var part in path[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (part is not ("." or "..") && !IsValidDirectoryPart(part)) return false;
        }
        return true;
    }

    private static bool IsValidDirectoryPart(string part)
    {
        if (part.IndexOfAny(InvalidNameChars) >= 0) return false;
        if (!OperatingSystem.IsWindows()) return true;
        if (part.Length > 255 || part.EndsWith(' ') || part.EndsWith('.')) return false;
        int dot = part.IndexOf('.');
        var name = (dot < 0 ? part : part[..dot]).TrimEnd().ToUpperInvariant();
        if (name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") return false;
        return !(name.Length == 4 && name[..3] is "COM" or "LPT" && name[3] is >= '1' and <= '9' or '¹' or '²' or '³');
    }

    public static bool IsDescendantOf(string path, string root)
    {
        string parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string child = Path.GetFullPath(path);
        return !Comparer.Equals(parent, child) &&
               child.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar, Comparison);
    }
}
