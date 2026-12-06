using System.Diagnostics;

namespace Janus.Runtime;

internal static class CustomizationProcessEnvironment
{
    private static readonly string[] StandardVariables =
    [
        "PATH", "PATHEXT", "SystemRoot", "WINDIR", "ComSpec", "HOME", "USERPROFILE", "HOMEDRIVE", "HOMEPATH",
        "TEMP", "TMP", "TMPDIR", "APPDATA", "LOCALAPPDATA", "ProgramData", "ProgramFiles", "ProgramFiles(x86)",
        "DOTNET_ROOT", "PSModulePath", "LANG", "LC_ALL"
    ];

    internal static void CopyStandardVariables(ProcessStartInfo start)
    {
        start.Environment.Clear();
        foreach (var name in StandardVariables)
            if (Environment.GetEnvironmentVariable(name) is { } value) start.Environment[name] = value;
    }

    internal static string? FindOnPath(string command)
    {
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = entry.Trim('"');
            if (!Path.IsPathFullyQualified(directory)) continue;
            var path = Path.Combine(directory, command);
            if (File.Exists(path)) return path;
        }
        return null;
    }
}
