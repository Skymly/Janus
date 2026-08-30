namespace Janus.Host;

public static class WorkspacePath
{
    public const string MissingFolder = "Choose an existing workspace folder first.";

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

        if (string.IsNullOrWhiteSpace(trimmed) || !Directory.Exists(trimmed))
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
