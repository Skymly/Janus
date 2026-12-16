using System.Text;
using System.Text.RegularExpressions;

namespace Janus.Runtime;

public enum ApprovalVerdictKind
{
    Allow,
    Ask,
    Deny
}

public sealed record ApprovalEvaluation(ApprovalVerdictKind Verdict, string Reason);

public sealed record ApprovalContext(
    ApprovalKind Kind,
    string Summary,
    string Workspace,
    string? Path = null,
    string? Command = null,
    string? Server = null,
    string? ToolName = null,
    string? Arguments = null);

public static class ApprovalRules
{
    private static readonly Regex[] CatastrophicCommandPatterns =
    [
        new(@"\brm(?:\.exe)?\b[^\r\n]*[ \t](?:--recursive\b|-[a-z]*r[a-z]*\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"\bdel\s+[^\r\n]*(\/s|\/q)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"\b(rd|rmdir)\s+[^\r\n]*\/s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"\bremove-item\b[^\r\n]*-recurse\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"\b(format|diskpart|bcdedit|shutdown|restart-computer|stop-computer)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"\breg\s+(delete|add)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"\bgit(?:\.exe)?\b[^\r\n]*\bpush\b[^\r\n]*(--force|-f\b|--force-with-lease)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"\bgit(?:\.exe)?\b[^\r\n]*\breset\b[^\r\n]*--hard\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"\bgit(?:\.exe)?\b[^\r\n]*\bclean\b[^\r\n]*[ \t](?:--force\b|-[a-z]*f)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"\b(sudo|runas)\b|-verb\s+runas\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"\b(curl|wget|iwr|invoke-webrequest|invoke-restmethod)\b[^\r\n]*\|\s*(sh|bash|zsh|pwsh|powershell|iex|invoke-expression)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
    ];

    private static readonly string[] SensitiveTargetSubstrings =
    [
        "ahp-token",
        "providers.json",
        ".ssh",
        "id_rsa",
        "id_ed25519",
        ".aws/credentials",
        ".aws\\credentials"
    ];

    private static readonly HashSet<string> ReadOnlyExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "dir", "ls", "pwd", "tree", "type", "cat", "head", "tail", "wc",
        "findstr", "rg", "grep", "where", "which", "echo"
    };

    private static readonly HashSet<string> SafeGitSubcommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "status", "diff", "log", "show", "rev-parse", "ls-files"
    };

    private static readonly HashSet<string> SafeDotnetSubcommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "build", "test", "restore", "format", "--version", "--info", "--list-sdks"
    };

    private static readonly HashSet<string> SafeNpmSubcommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "test", "ci", "--version", "-v"
    };

    private static readonly HashSet<string> SafeNpmRunScripts = new(StringComparer.OrdinalIgnoreCase)
    {
        "build", "test", "lint", "typecheck", "check"
    };

    private static readonly HashSet<string> SafePnpmYarnSubcommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "test", "build", "lint", "typecheck", "--version"
    };

    private static readonly HashSet<string> SafeCargoSubcommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "test", "check", "build", "--version"
    };

    private static readonly HashSet<string> SafeGoSubcommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "test", "build", "vet", "version"
    };

    public static bool IsCatastrophic(ApprovalContext ctx, out string reason)
    {
        var command = ctx.Kind == ApprovalKind.McpTool ? ctx.Arguments : ctx.Command;
        foreach (var text in new[] { ctx.Path, command })
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            foreach (var marker in SensitiveTargetSubstrings)
            {
                if (text.Contains(marker, StringComparison.OrdinalIgnoreCase))
                {
                    reason = $"References sensitive target '{marker}'.";
                    return true;
                }
            }
        }

        if (ctx.Kind == ApprovalKind.WriteFile && IsSensitiveWritePath(ctx.Path))
        {
            reason = $"Targets sensitive file '{ctx.Path}'.";
            return true;
        }

        if (!string.IsNullOrWhiteSpace(command))
        {
            foreach (var pattern in CatastrophicCommandPatterns)
            {
                if (pattern.IsMatch(command))
                {
                    reason = "Matches destructive or privileged command pattern.";
                    return true;
                }
            }
        }

        reason = string.Empty;
        return false;
    }

    public static ApprovalEvaluation EvaluateAuto(ApprovalContext ctx)
    {
        if (IsCatastrophic(ctx, out var danger))
        {
            return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "High-risk action blocked from auto-approval: " + danger);
        }

        switch (ctx.Kind)
        {
            case ApprovalKind.WriteFile:
                try
                {
                    WorkspacePath.Resolve(ctx.Workspace, ctx.Path ?? string.Empty);
                    return new ApprovalEvaluation(ApprovalVerdictKind.Allow, "In-workspace file write.");
                }
                catch (Exception)
                {
                    return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "Target path is outside workspace.");
                }

            case ApprovalKind.RunCommand:
                if (string.IsNullOrWhiteSpace(ctx.Command))
                {
                    return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "Command is empty.");
                }

                if (!TrySplitSafeAndChain(ctx.Command, out var segments))
                {
                    return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "Command uses shell redirection, pipes, or chaining outside the auto-approval allowlist.");
                }

                foreach (var segment in segments)
                {
                    if (!IsSafeCommandSegment(segment, ctx.Workspace))
                    {
                        return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "Command is outside the auto-approval allowlist.");
                    }
                }

                return new ApprovalEvaluation(ApprovalVerdictKind.Allow, "Safe workspace inspection/build/test command.");

            case ApprovalKind.McpTool:
                return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "MCP tool calls require confirmation in auto mode.");

            case ApprovalKind.WriteMemory:
                return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "Persistent Memory writes require their own approval.");

            case ApprovalKind.RunHook:
                return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "Hook processes require their own approval.");

            default:
                return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "Unknown approval kind.");
        }
    }

    private static bool IsSensitiveWritePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var normalized = path.Replace('\\', '/').Trim();
        var fileName = Path.GetFileName(normalized);
        if (string.Equals(fileName, ".env", StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith(".env.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var ext = Path.GetExtension(fileName);
        if (string.Equals(ext, ".pem", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".key", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".pfx", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (normalized.Equals(".git/config", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith("/.git/config", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/.git/hooks/", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith(".git/hooks/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static bool TrySplitSafeAndChain(string command, out List<string> segments)
    {
        segments = [];
        if (command.IndexOfAny(['\r', '\n']) >= 0)
        {
            return false;
        }

        var current = new StringBuilder();
        char quote = '\0';
        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }

                current.Append(c);
                continue;
            }

            if (c is '"' or '\'')
            {
                quote = c;
                current.Append(c);
                continue;
            }

            if (c is '>' or '<' or '|' or ';' or '`')
            {
                return false;
            }

            if (c == '$' && i + 1 < command.Length && command[i + 1] == '(')
            {
                return false;
            }

            if (c == '&')
            {
                if (i + 1 < command.Length && command[i + 1] == '&')
                {
                    var part = current.ToString().Trim();
                    if (part.Length == 0)
                    {
                        return false;
                    }

                    segments.Add(part);
                    current.Clear();
                    i++;
                    continue;
                }

                return false;
            }

            current.Append(c);
        }

        if (quote != '\0')
        {
            return false;
        }

        var tail = current.ToString().Trim();
        if (tail.Length == 0)
        {
            return false;
        }

        segments.Add(tail);
        return segments.Count > 0;
    }

    private static bool IsSafeCommandSegment(string segment, string workspace)
    {
        var tokens = Tokenize(segment);
        if (tokens.Count == 0)
        {
            return false;
        }

        var exe = tokens[0];
        if (string.Equals(exe, "cd", StringComparison.OrdinalIgnoreCase))
        {
            return IsSafeCd(tokens, workspace);
        }

        if (ReadOnlyExecutables.Contains(exe))
        {
            return true;
        }

        if (string.Equals(exe, "git", StringComparison.OrdinalIgnoreCase))
        {
            return IsSafeGit(tokens);
        }

        if (string.Equals(exe, "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return tokens.Count >= 2 && SafeDotnetSubcommands.Contains(tokens[1]);
        }

        if (string.Equals(exe, "npm", StringComparison.OrdinalIgnoreCase))
        {
            if (tokens.Count >= 2 && SafeNpmSubcommands.Contains(tokens[1]))
            {
                return true;
            }

            return tokens.Count >= 3
                && string.Equals(tokens[1], "run", StringComparison.OrdinalIgnoreCase)
                && SafeNpmRunScripts.Contains(tokens[2]);
        }

        if (string.Equals(exe, "pnpm", StringComparison.OrdinalIgnoreCase)
            || string.Equals(exe, "yarn", StringComparison.OrdinalIgnoreCase))
        {
            return tokens.Count >= 2 && SafePnpmYarnSubcommands.Contains(tokens[1]);
        }

        if (string.Equals(exe, "npx", StringComparison.OrdinalIgnoreCase))
        {
            return tokens.Count >= 2 && string.Equals(tokens[1], "tsc", StringComparison.OrdinalIgnoreCase);
        }

        if (string.Equals(exe, "cargo", StringComparison.OrdinalIgnoreCase))
        {
            return tokens.Count >= 2 && SafeCargoSubcommands.Contains(tokens[1]);
        }

        if (string.Equals(exe, "go", StringComparison.OrdinalIgnoreCase))
        {
            return tokens.Count >= 2 && SafeGoSubcommands.Contains(tokens[1]);
        }

        if (string.Equals(exe, "pytest", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(exe, "node", StringComparison.OrdinalIgnoreCase))
        {
            return tokens.Count == 2 && tokens[1] is "-v" or "--version" or "--check"
                || (tokens.Count >= 3 && string.Equals(tokens[1], "--check", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(exe, "python", StringComparison.OrdinalIgnoreCase)
            || string.Equals(exe, "python3", StringComparison.OrdinalIgnoreCase)
            || string.Equals(exe, "py", StringComparison.OrdinalIgnoreCase))
        {
            return tokens.Count == 2 && (string.Equals(tokens[1], "--version", StringComparison.OrdinalIgnoreCase) || tokens[1] == "-V");
        }

        return false;
    }

    private static bool IsSafeCd(List<string> tokens, string workspace)
    {
        var idx = 1;
        if (idx < tokens.Count && string.Equals(tokens[idx], "/d", StringComparison.OrdinalIgnoreCase))
        {
            idx++;
        }

        if (idx >= tokens.Count)
        {
            return true;
        }

        if (idx != tokens.Count - 1)
        {
            return false;
        }

        var target = tokens[idx];
        if (target == ".")
        {
            return true;
        }

        try
        {
            WorkspacePath.Resolve(workspace, target);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsSafeGit(List<string> tokens)
    {
        if (tokens.Count < 2)
        {
            return false;
        }

        var sub = tokens[1];
        if (SafeGitSubcommands.Contains(sub))
        {
            return true;
        }

        if (string.Equals(sub, "branch", StringComparison.OrdinalIgnoreCase))
        {
            for (var i = 2; i < tokens.Count; i++)
            {
                if (tokens[i] is "-d" or "-D" or "-m" or "-M" or "-f" or "--delete" or "--force")
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    private static List<string> Tokenize(string segment)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        char quote = '\0';
        var hasToken = false;

        foreach (var c in segment)
        {
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                else
                {
                    current.Append(c);
                }

                continue;
            }

            if (c is '"' or '\'')
            {
                quote = c;
                hasToken = true;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }

                continue;
            }

            hasToken = true;
            current.Append(c);
        }

        if (hasToken)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }
}
