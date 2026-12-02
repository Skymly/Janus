namespace Janus.Runtime;

internal static class WorkspacePath
{
    public static string Resolve(string workspace, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new InvalidOperationException("Path is required.");
        }

        var root = CanonicalDirectory(workspace);
        var full = Canonicalize(Path.GetFullPath(Path.Combine(workspace, relativePath)));
        if (!IsInside(root, full))
        {
            throw new InvalidOperationException("Path escapes the workspace.");
        }

        return full;
    }

    internal static string CanonicalDirectory(string workspace) =>
        Canonicalize(Path.GetFullPath(workspace));

    internal static bool IsInside(string root, string full)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(root);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (full.Equals(trimmed, comparison))
        {
            return true;
        }

        var separator = Path.DirectorySeparatorChar;
        var prefix = trimmed.EndsWith(separator) ? trimmed : trimmed + separator;
        return full.StartsWith(prefix, comparison);
    }

    private static string Canonicalize(string fullPath)
    {
        return Canonicalize(fullPath, 0);
    }

    private static string Canonicalize(string fullPath, int depth)
    {
        if (depth > 40)
        {
            throw new InvalidOperationException("Path escapes the workspace.");
        }

        var pathRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(pathRoot))
        {
            return fullPath;
        }

        var relative = Path.GetRelativePath(pathRoot, fullPath);
        var current = Path.GetFullPath(pathRoot);
        if (relative is "." or "")
        {
            return ResolveLink(current, depth);
        }

        var missing = new List<string>();
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (segment.Length == 0 || segment == ".")
            {
                continue;
            }

            if (missing.Count > 0 || !Exists(Path.Combine(current, segment)))
            {
                missing.Add(segment);
                continue;
            }

            current = ResolveLink(Path.Combine(current, segment), depth);
        }

        foreach (var segment in missing)
        {
            current = Path.Combine(current, segment);
        }

        return Path.GetFullPath(current);
    }

    private static string ResolveLink(string path, int depth)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        FileSystemInfo? target;
        try
        {
            target = info.ResolveLinkTarget(returnFinalTarget: true);
        }
        catch (IOException)
        {
            throw new InvalidOperationException("Path escapes the workspace.");
        }

        if (target is null)
        {
            return Path.GetFullPath(path);
        }

        var resolved = target.FullName;
        if (!Path.IsPathRooted(resolved))
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(path));
            resolved = parent is null ? resolved : Path.Combine(parent, resolved);
        }

        resolved = Path.GetFullPath(resolved);
        if (resolved.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
        {
            return resolved;
        }

        return Canonicalize(resolved, depth + 1);
    }

    private static bool Exists(string path) => Directory.Exists(path) || File.Exists(path);
}
