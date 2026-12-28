using System.Text.RegularExpressions;

namespace Janus.Runtime;

internal sealed class CommandEnvironment
{
    private static readonly string[] Supported = ["powershell", "pwsh", "python", "sh", "bash"];
    private readonly Dictionary<string,string> _paths = [];
    private readonly Func<string,string?> _locate;

    internal CommandEnvironment(Func<string,string?>? locate = null)
    {
        _locate = locate ?? Find;
        foreach (var shell in Supported)
            if (_locate(shell) is { } file) _paths.Add(shell, file);
    }

    internal string Probe(string[] names)
    {
        if (names is not { Length: > 0 and <= 12 } ||
            names.Any(n => n is not { Length: > 0 and <= 64 } || !char.IsAsciiLetterOrDigit(n[0]) ||
                !n.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')))
            throw new ArgumentException("Use 1-12 bare executable names without paths or extensions.");
        return string.Join("\n", names.Distinct(StringComparer.Ordinal).Select(n =>
            $"{n}: {(_locate(n) == null ? "not found" : "found")}"));
    }

    internal string Available => _paths.Count > 0 ? string.Join(", ", _paths.Keys) : "none";
    internal string? Interpreter(string? name) => name == null ? null : _paths.GetValueOrDefault(name);
    internal string ScriptHelp => $"Multiline. Available: {Available}. PowerShell propagates the last native exit unless explicitly overridden; check earlier exits yourself. Bash uses pipefail. Python uses UTF-8 mode. For node use RunProcess with argv. Checks as RunProcess.";
    internal const string OuterHint = "Outer exit only. Prefer RunProcess with executable + arguments[]; inspect logs via ReadCommandOutput, not a pipeline.";
    internal static string ShellHelp => (OperatingSystem.IsWindows() ? "Single-line cmd.exe. No PowerShell pipelines. " : "Run via /bin/sh. ") + OuterHint;

    internal static bool IsShell(string executable) =>
        Path.GetFileNameWithoutExtension(executable).ToLowerInvariant() is
            "cmd" or "powershell" or "pwsh" or "sh" or "bash" or "dash" or "zsh" or "fish" or "ksh";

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
