using Janus.Runtime;

namespace Janus.Host;

internal static class StaticRuleLoader
{
    internal const int DefaultCharacterBudget = 16 * 1024;

    internal static StaticRulesSnapshot Load(string dataDirectory, string workspace, int characterBudget = DefaultCharacterBudget,
        IReadOnlyList<PluginPackage>? plugins = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(characterBudget);
        var parts = new Stack<string>();
        var remaining = characterBudget;
        var truncated = false;
        char[]? buffer = null;

        // Spend the budget from highest priority down; the stack restores prompt order.
        ReadDirectory(workspace, Path.Combine(".janus", "rules"), global: false);
        if (!truncated) ReadFile(workspace, "AGENTS.md", rootRule: true);
        ReadPlugins(KnowledgeScope.Workspace);
        if (!truncated) ReadDirectory(dataDirectory, Path.Combine("customizations", "rules"), global: true);
        ReadPlugins(KnowledgeScope.Global);
        return parts.Count == 0 && !truncated ? StaticRulesSnapshot.Empty : new(string.Join("\n\n", parts), truncated);

        void ReadPlugins(KnowledgeScope scope)
        {
            foreach (var plugin in (plugins ?? []).Reverse())
            {
                if (plugin.Info.Scope != scope) continue;
                foreach (var rule in plugin.Rules.Where(rule => rule.Metadata is null).OrderByDescending(rule => rule.Path, StringComparer.Ordinal))
                {
                    if (truncated) return;
                    Add(rule.Text);
                }
            }
        }

        void ReadDirectory(string root, string relativeDirectory, bool global)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                return;
            }

            try
            {
                var directory = Janus.Runtime.WorkspacePath.Resolve(root, relativeDirectory);
                if (!Directory.Exists(directory))
                {
                    return;
                }

                var names = Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileName)
                    .Where(name => name is not null && name.EndsWith(".md", StringComparison.Ordinal))
                    .OrderByDescending(name => name, StringComparer.Ordinal);
                foreach (var name in names)
                {
                    if (truncated)
                    {
                        break;
                    }

                    if (global)
                    {
                        ReadFile(directory, name!);
                    }
                    else
                    {
                        ReadFile(root, Path.Combine(relativeDirectory, name!));
                    }
                }
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
            }
        }

        void ReadFile(string root, string relativePath, bool rootRule = false)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                return;
            }

            try
            {
                var path = Janus.Runtime.WorkspacePath.Resolve(root, relativePath);
                if (!rootRule && CustomizationMarkdown.HasPaths(path)) return;
                var file = new FileInfo(path);
                if (!file.Exists || file.Length == 0)
                {
                    return;
                }

                using var reader = new StreamReader(path);
                buffer ??= new char[characterBudget + 1];
                var room = Math.Max(0, remaining - (parts.Count == 0 ? 0 : 2));
                var count = reader.ReadBlock(buffer, 0, room + 1);
                Add(buffer.AsSpan(0, count));
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
            }
        }

        void Add(ReadOnlySpan<char> text)
        {
            if (text.IsEmpty) return;
            var separator = parts.Count == 0 ? 0 : 2;
            var room = Math.Max(0, remaining - separator);
            truncated = text.Length > room;
            var take = Math.Min(room, text.Length);
            if (truncated && take > 0 && char.IsHighSurrogate(text[take - 1]) && char.IsLowSurrogate(text[take])) take--;
            if (take == 0) return;
            parts.Push(text[..take].ToString());
            remaining -= separator + take;
        }
    }

    // Missing, unreadable or out-of-scope rules must not prevent a Turn from starting.
    private static bool IsUnavailable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException;
}
