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
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Path escapes the workspace.");
        }

        return full;
    }
}
