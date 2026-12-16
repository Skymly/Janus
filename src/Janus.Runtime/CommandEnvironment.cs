using System.Text.RegularExpressions;

namespace Janus.Runtime;

internal sealed class CommandEnvironment
{
    private static readonly string[] Supported = ["powershell", "pwsh", "python", "sh", "bash"];
    private readonly Dictionary<string,string> _paths = [];

    internal CommandEnvironment(Func<string,string?>? locate = null)
    {
        foreach (var shell in Supported)
            if ((locate ?? Find)(shell) is { } file) _paths.Add(shell, file);
    }

    internal string Available => _paths.Count > 0 ? string.Join(", ", _paths.Keys) : "none";
    internal string? Interpreter(string? name) => name == null ? null : _paths.GetValueOrDefault(name);
    internal string ScriptHelp => $"Multiline. Available: {Available}. For node use RunProcess with argv. Checks as RunCommand.";
    internal static string ShellHelp => OperatingSystem.IsWindows() ? "Single-line cmd.exe. No PowerShell pipelines." : "Run via /bin/sh.";

    private static string? Find(string name)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var folder = dir.Trim('"');
            if (!Path.IsPathFullyQualified(folder)) continue;
            var file = Path.Combine(folder, OperatingSystem.IsWindows() ? name + ".exe" : name);
            if (!File.Exists(file)) continue;
            if (OperatingSystem.IsWindows())
            {
                if (file.Contains(@"\Microsoft\WindowsApps\",StringComparison.OrdinalIgnoreCase)) continue;
                return file;
            }
            try
            {
                if ((File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0)
                    return file;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    internal static bool PowerShellInCmd(string command)
    {
        // Only inspect command positions outside quoted arguments. Explicit nested shells keep their own grammar.
        var segment = 0;
        var quoted = false;
        for (var i = 0; i <= command.Length; i++)
        {
            if (i < command.Length)
            {
                if (command[i] == '^' && !quoted) { i++; continue; }
                if (command[i] == '"') quoted = !quoted;
                if (quoted || command[i] is not ('|' or '&')) continue;
            }
            if (Regex.IsMatch(command[segment..i], @"^\s*(?:\$(?:env:|\w+\s*=)|(?:Get-ChildItem|Select-Object|Where-Object|ForEach-Object|Write-Output|Get-Content|Set-Content|Out-File)\b)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return true;
            segment = i + 1;
        }
        return false;
    }
}
