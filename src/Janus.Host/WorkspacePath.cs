namespace Janus.Host;

public static class WorkspacePath
{
    public const string MissingFolder = "Choose an existing workspace folder first.";

    // Scope implicit and legacy CoWork paths to this Host, including isolated test hosts.
    internal static string Resolve(string dataDirectory, string mode, string workspace) =>
        string.IsNullOrWhiteSpace(workspace) && mode.Equals("cowork", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(Path.GetFullPath(dataDirectory), "cowork")
            : workspace;

    public static bool TryAccept(string mode, string? path, out string accepted, out string? error)
    {
        var trimmed = (path ?? "").Trim();
        var cowork = string.Equals(mode, "cowork", StringComparison.OrdinalIgnoreCase);
        if (cowork && trimmed.Length == 0)
        {
            accepted = "";
            error = null;
            return true;
        }

        if (string.IsNullOrWhiteSpace(trimmed) ||
            (OperatingSystem.IsWindows() && Path.IsPathRooted(trimmed) && !Path.IsPathFullyQualified(trimmed)) ||
            !Directory.Exists(trimmed))
        {
            accepted = "";
            error = MissingFolder;
            return false;
        }

        accepted = trimmed;
        error = null;
        return true;
    }
}
