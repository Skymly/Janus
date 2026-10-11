namespace Janus.Runtime;

internal static class WorkspacePath
{
    public static string Resolve(string workspace, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new InvalidOperationException("Path is required.");
        }

        var full = Path.GetFullPath(Path.Combine(workspace, relativePath));
        var root = Path.GetFullPath(workspace);
        if (!IsInside(root, full))
        {
            throw new InvalidOperationException("Path escapes the workspace.");
        }

        return full;
    }

    internal static bool IsInside(string root, string full)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(root);
        if (full.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var separator = Path.DirectorySeparatorChar;
        var prefix = trimmed.EndsWith(separator) ? trimmed : trimmed + separator;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
