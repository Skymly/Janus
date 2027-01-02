using System.ComponentModel;
using System.Text;
using System.Text.RegularExpressions;

namespace Janus.Runtime;

public sealed record MentionFileList(string[] Paths, bool Truncated);

public sealed partial class WorkspaceTools
{
    private const int DefaultListMaxDepth = 2;
    private const int DefaultMaxEntries = 200;
    private const int DefaultMaxMatches = 100;
    private const int MaxGrepFileBytes = 1024 * 1024;
    private const int MaxGrepOutputChars = 64 * 1024;
    private const int MaxScannedEntries = 4096;
    private const string ScanLimit = "(truncated: directory scan limit reached; narrow path)";

    private static string[] ScanDirectory(string dir, ref int remaining, CancellationToken cancellationToken)
    {
        var entries = new List<string>();
        foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (--remaining < 0) break;
            entries.Add(entry);
        }
        entries.Sort(StringComparer.OrdinalIgnoreCase);
        return entries.ToArray();
    }

    private static readonly HashSet<string> DefaultIgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        "bin",
        "obj",
        "node_modules",
        ".vs",
        ".idea"
    };

    public string ReadFile(string path, int? startLine, int? endLine) => ReadText(path, startLine, endLine, 0);

    private string ReadText(string path, int? startLine, int? endLine, int startChar)
    {
        var full = WorkspacePath.Resolve(_request.Workspace, path);
        if (!File.Exists(full))
        {
            _toolOutcome = ToolOutcome.Failed;
            return Directory.Exists(full) ? "(is a directory: " + path + ")" : "(missing file: " + path + ")";
        }
        var slice = WorkspaceText.Read(full, _limits.ReadFileChars, startLine, endLine, Math.Max(0, startChar), _cancellationToken);
        if (slice.Binary) _toolOutcome = ToolOutcome.Skipped;
        else ObservePath(Path.GetRelativePath(_request.Workspace,full));
        return slice.Text;
    }

    public async Task<string> ReadFileAsync(string path, int? startLine = null, int? endLine = null, int startChar = 0)
    {
        var rules = await ApplyPathRulesAsync(path).ConfigureAwait(false);
        var content = ReadText(path, startLine, endLine, startChar);
        return rules.Added ? "Applicable path Rules (guidance only):\n" + rules.Text + "\n\nFile content:\n" + content : content;
    }

    [Description("List files and subdirectories inside a workspace directory. Skips .git, bin, obj, and node_modules by default.")]
    public Task<string> ListDirAsync(string path = ".", int maxDepth = DefaultListMaxDepth, int maxEntries = DefaultMaxEntries)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var root = WorkspacePath.CanonicalDirectory(_request.Workspace);
        var target = string.IsNullOrWhiteSpace(path) || path == "."
            ? root
            : WorkspacePath.Resolve(_request.Workspace, path);

        if (!Directory.Exists(target))
        {
            _toolOutcome = ToolOutcome.Failed;
            return Task.FromResult(File.Exists(target) ? "(is a file: " + path + ")" : "(missing directory: " + path + ")");
        }

        var depthLimit = Math.Clamp(maxDepth, 1, 8);
        var entryLimit = Math.Clamp(maxEntries, 1, 500);
        var entries = new List<string>();
        var truncated = false;
        var remaining = MaxScannedEntries;

        void Walk(string dir, int depth)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            IEnumerable<string> children;
            try
            {
                children = ScanDirectory(dir, ref remaining, _cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            foreach (var child in children)
            {
                if (entries.Count >= entryLimit)
                {
                    truncated = true;
                    return;
                }

                var isDir = Directory.Exists(child);
                var name = Path.GetFileName(child);
                if (isDir && DefaultIgnoredDirectories.Contains(name))
                {
                    continue;
                }

                if (!IsSafeWorkspaceEntry(root, child))
                {
                    continue;
                }

                var relative = Path.GetRelativePath(root, child).Replace('\\', '/');
                if (!isDir) ObservePath(relative);
                entries.Add(isDir ? relative + "/" : relative);

                if (isDir && depth < depthLimit && remaining > 0)
                {
                    Walk(child, depth + 1);
                    if (truncated) return;
                }
            }
        }

        Walk(target, 1);

        if (remaining <= 0) entries.Add(ScanLimit);
        if (entries.Count == 0)
        {
            return Task.FromResult("(empty directory)");
        }

        var sb = new StringBuilder();
        foreach (var entry in entries)
        {
            sb.AppendLine(entry);
        }

        if (truncated)
        {
            sb.Append($"(truncated at {entryLimit} entries)");
        }

        return Task.FromResult(sb.ToString().TrimEnd());
    }

    [Description("Find files in the workspace matching a glob pattern (supports *, **, ?). Skips .git, bin, obj, and node_modules by default.")]
    public Task<string> GlobAsync(string pattern, string? path = null, int maxResults = DefaultMaxEntries)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(pattern))
        {
            _toolOutcome = ToolOutcome.Failed;
            return Task.FromResult("Glob pattern cannot be empty.");
        }

        var root = WorkspacePath.CanonicalDirectory(_request.Workspace);
        var searchRoot = string.IsNullOrWhiteSpace(path) || path == "."
            ? root
            : WorkspacePath.Resolve(_request.Workspace, path);

        if (!Directory.Exists(searchRoot))
        {
            _toolOutcome = ToolOutcome.Failed;
            return Task.FromResult("(missing directory: " + path + ")");
        }

        var matcher = CompileGlobRegex(pattern.Replace('\\', '/').Trim());
        var limit = Math.Clamp(maxResults, 1, 500);
        var results = new List<string>();
        var truncated = false;

        bool limited = false;
        foreach (var file in EnumerateSafeFiles(root, searchRoot, () => limited=true, _cancellationToken))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var relToSearch = Path.GetRelativePath(searchRoot, file).Replace('\\', '/');
            var relToRoot = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (!matcher.IsMatch(relToSearch) && !matcher.IsMatch(relToRoot))
            {
                continue;
            }

            if (results.Count >= limit)
            {
                truncated = true;
                break;
            }

            results.Add(relToRoot);
        }

        if (limited) results.Add(ScanLimit);
        if (results.Count == 0)
        {
            return Task.FromResult("(no files matched: " + pattern + ")");
        }

        var sb = new StringBuilder();
        foreach (var match in results)
        {
            sb.AppendLine(match);
        }

        if (truncated)
        {
            sb.Append($"(truncated at {limit} matches)");
        }

        return Task.FromResult(sb.ToString().TrimEnd());
    }

    [Description("Search workspace text files for a substring or regular expression. Returns relativePath:lineNumber:lineText matches.")]
    public Task<string> GrepAsync(
        string pattern,
        string? path = null,
        string? glob = null,
        bool regex = false,
        bool ignoreCase = true,
        int maxMatches = DefaultMaxMatches)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(pattern))
        {
            _toolOutcome = ToolOutcome.Failed;
            return Task.FromResult("Search pattern cannot be empty.");
        }

        Regex? compiledRegex = null;
        if (regex)
        {
            try
            {
                var options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
                compiledRegex = new Regex(pattern, options, TimeSpan.FromSeconds(2));
            }
            catch (ArgumentException ex)
            {
                _toolOutcome = ToolOutcome.Failed;
                return Task.FromResult("Invalid regex pattern: " + ex.Message);
            }
        }

        var root = WorkspacePath.CanonicalDirectory(_request.Workspace);
        var target = string.IsNullOrWhiteSpace(path) || path == "."
            ? root
            : WorkspacePath.Resolve(_request.Workspace, path);

        IEnumerable<string> files;
        bool limited = false;
        int oversized = 0, unreadable = 0, binary = 0;
        if (File.Exists(target))
        {
            files = [target];
        }
        else if (Directory.Exists(target))
        {
            files = EnumerateSafeFiles(root, target, () => limited=true, _cancellationToken);
        }
        else
        {
            _toolOutcome = ToolOutcome.Failed;
            return Task.FromResult("(missing path: " + path + ")");
        }

        Regex? globRegex = string.IsNullOrWhiteSpace(glob) ? null : CompileGlobRegex(glob.Replace('\\', '/').Trim());
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var limit = Math.Clamp(maxMatches, 1, 300);
        var matches = 0;
        var truncated = false;
        var sb = new StringBuilder();

        foreach (var file in files)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (globRegex is not null && !globRegex.IsMatch(rel) && !globRegex.IsMatch(Path.GetFileName(file)))
            {
                continue;
            }

            FileInfo info;
            try
            {
                info = new FileInfo(file);
                if (!info.Exists) { unreadable++; continue; }
                if (info.Length > MaxGrepFileBytes) { oversized++; continue; }
                var slice = WorkspaceText.Read(file, MaxGrepFileBytes, token: _cancellationToken);
                if (slice.Binary) { binary++; continue; }
                using var reader = new StringReader(slice.Text);
                var lineNo = 0;
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    lineNo++;
                    var isMatch = compiledRegex is not null
                        ? compiledRegex.IsMatch(line)
                        : line.Contains(pattern, comparison);
                    if (!isMatch)
                    {
                        continue;
                    }

                    if (matches >= limit || sb.Length >= MaxGrepOutputChars)
                    {
                        truncated = true;
                        break;
                    }

                    var snippet = line.Length > 300 ? line[..300] + "..." : line;
                    sb.Append(rel).Append(':').Append(lineNo).Append(':').AppendLine(snippet);
                    matches++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or RegexMatchTimeoutException)
            {
                unreadable++;
                continue;
            }

            if (truncated)
            {
                break;
            }
        }

        if (limited) sb.AppendLine(ScanLimit);
        if (oversized + unreadable + binary > 0)
        {
            sb.AppendLine($"(incomplete search: {oversized} files over {MaxGrepFileBytes} bytes, {unreadable} unavailable or timed out, {binary} binary)");
            if (File.Exists(target)) _toolOutcome = ToolOutcome.Failed;
        }
        else if (matches == 0 && !limited)
        {
            return Task.FromResult("(no matches found)");
        }

        if (truncated)
        {
            sb.Append($"(truncated at {matches} matches)");
        }

        return Task.FromResult(sb.ToString().TrimEnd());
    }

    internal static MentionFileList MentionFiles(string workspace, string directory = "",
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace)) return new([], false);
        var root = WorkspacePath.CanonicalDirectory(workspace);
        var start = root;
        if (directory.Length > 0)
        {
            // A narrowed scan must follow the same directory rules as a walk from the root.
            foreach (var segment in directory.Split('/'))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (segment is "" or "." or ".." || segment.Contains('\\') || segment.Contains(':') ||
                    DefaultIgnoredDirectories.Contains(segment)) return new([], false);
                start = Path.Combine(start, segment);
                if (!IsSafeWorkspaceEntry(root, start) || !Directory.Exists(start)) return new([], false);
            }
        }
        // Keep even maximally escaped paths within the AHP message budget.
        var remaining = 512 * 1024;
        var truncated = false;
        var paths = new List<string>();
        foreach (var file in EnumerateSafeFiles(root, start, () => truncated = true, cancellationToken))
        {
            var path = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            if (path.Any(char.IsControl)) continue;
            if ((remaining -= path.Length) < 0)
            {
                truncated = true;
                break;
            }
            paths.Add(path);
        }
        return new(paths.ToArray(), truncated);
    }

    private static IEnumerable<string> EnumerateSafeFiles(string workspaceRoot, string startDirectory, Action onLimit, CancellationToken cancellationToken)
    {
        int remaining = MaxScannedEntries;
        var stack = new Stack<string>();
        stack.Push(startDirectory);

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            string[] entries;
            try
            {
                entries = ScanDirectory(dir, ref remaining, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var subdirs = new List<string>();
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsSafeWorkspaceEntry(workspaceRoot, entry))
                {
                    continue;
                }

                if (Directory.Exists(entry))
                {
                    if (!DefaultIgnoredDirectories.Contains(Path.GetFileName(entry)))
                    {
                        subdirs.Add(entry);
                    }
                }
                else if (File.Exists(entry))
                {
                    yield return entry;
                }
            }

            if (remaining < 0 || (remaining == 0 && (stack.Count > 0 || subdirs.Count > 0)))
            {
                onLimit();
                yield break;
            }
            for (var i = subdirs.Count - 1; i >= 0; i--)
            {
                stack.Push(subdirs[i]);
            }
        }
    }

    private static bool IsSafeWorkspaceEntry(string workspaceRoot, string candidatePath)
    {
        try
        {
            var attrs = File.GetAttributes(candidatePath);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                var target = File.ResolveLinkTarget(candidatePath, returnFinalTarget: true);
                if (target is null || !WorkspacePath.IsInside(workspaceRoot, Path.GetFullPath(target.FullName)))
                {
                    return false;
                }
            }

            return WorkspacePath.IsInside(workspaceRoot, Path.GetFullPath(candidatePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static Regex CompileGlobRegex(string glob)
    {
        var sb = new StringBuilder("^");
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            if (c == '*')
            {
                if (i + 1 < glob.Length && glob[i + 1] == '*')
                {
                    i++;
                    if (i + 1 < glob.Length && glob[i + 1] == '/')
                    {
                        i++;
                        sb.Append("(?:.*/)?");
                    }
                    else
                    {
                        sb.Append(".*");
                    }
                }
                else
                {
                    sb.Append("[^/]*");
                }
            }
            else if (c == '?')
            {
                sb.Append("[^/]");
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
            }
        }

        sb.Append('$');
        var options = OperatingSystem.IsWindows()
            ? RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
            : RegexOptions.CultureInvariant;
        return new Regex(sb.ToString(), options, TimeSpan.FromSeconds(2));
    }
}
