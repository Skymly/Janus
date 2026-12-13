using System.ComponentModel;
using System.Text;
using System.Text.RegularExpressions;

namespace Janus.Runtime;

public sealed partial class WorkspaceTools
{
    private const int DefaultListMaxDepth = 2;
    private const int DefaultMaxEntries = 200;
    private const int DefaultMaxMatches = 100;
    private const long MaxGrepFileBytes = 1024 * 1024;
    private const int MaxGrepOutputChars = 64 * 1024;

    private static readonly HashSet<string> DefaultIgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        "bin",
        "obj",
        "node_modules",
        ".vs",
        ".idea"
    };

    public string ReadFile(string path, int? startLine, int? endLine)
    {
        if (startLine is null && endLine is null)
        {
            return ReadFile(path);
        }

        var full = WorkspacePath.Resolve(_request.Workspace, path);
        if (Directory.Exists(full))
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "(is a directory: " + path + ")";
        }

        if (!File.Exists(full))
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "(missing file: " + path + ")";
        }

        var start = Math.Max(1, startLine ?? 1);
        var requestedEnd = endLine.HasValue ? Math.Max(start, endLine.Value) : int.MaxValue;
        var limit = _limits.ReadFileChars;
        var sb = new StringBuilder();
        var totalLines = 0;
        var shownStart = 0;
        var shownEnd = 0;
        var truncated = false;

        using var reader = new StreamReader(full);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            totalLines++;
            if (totalLines < start || totalLines > requestedEnd)
            {
                continue;
            }

            if (truncated)
            {
                continue;
            }

            var formatted = $"{totalLines}|{line}";
            if (sb.Length + formatted.Length + 1 > limit)
            {
                truncated = true;
                continue;
            }

            if (shownStart == 0) shownStart = totalLines;
            shownEnd = totalLines;
            sb.Append(formatted).Append('\n');
        }

        if (totalLines == 0)
        {
            return "(empty file: " + path + ")";
        }

        if (start > totalLines)
        {
            return $"(startLine {start} exceeds file length of {totalLines} lines)";
        }

        if (truncated)
        {
            sb.Append($"(showing lines {shownStart}-{shownEnd} of {totalLines}; truncated at {limit} characters)");
        }
        else
        {
            sb.Append($"(showing lines {shownStart}-{shownEnd} of {totalLines})");
        }

        return sb.ToString();
    }

    [Description("Read a workspace file and load any matching path Rules. Optionally provide 1-based inclusive startLine and endLine to read a line range with line numbers.")]
    public async Task<string> ReadFileAsync(string path, int? startLine = null, int? endLine = null)
    {
        var rules = await ApplyPathRulesAsync(path).ConfigureAwait(false);
        var content = startLine is null && endLine is null
            ? ReadFile(path)
            : ReadFile(path, startLine, endLine);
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
            _toolOutcome = ToolOutcome.Skipped;
            return Task.FromResult(File.Exists(target) ? "(is a file: " + path + ")" : "(missing directory: " + path + ")");
        }

        var depthLimit = Math.Clamp(maxDepth, 1, 8);
        var entryLimit = Math.Clamp(maxEntries, 1, 500);
        var entries = new List<string>();
        var truncated = false;

        void Walk(string dir, int depth)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateFileSystemEntries(dir)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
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
                entries.Add(isDir ? relative + "/" : relative);

                if (isDir && depth < depthLimit)
                {
                    Walk(child, depth + 1);
                    if (truncated) return;
                }
            }
        }

        Walk(target, 1);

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
            _toolOutcome = ToolOutcome.Skipped;
            return Task.FromResult("Glob pattern cannot be empty.");
        }

        var root = WorkspacePath.CanonicalDirectory(_request.Workspace);
        var searchRoot = string.IsNullOrWhiteSpace(path) || path == "."
            ? root
            : WorkspacePath.Resolve(_request.Workspace, path);

        if (!Directory.Exists(searchRoot))
        {
            _toolOutcome = ToolOutcome.Skipped;
            return Task.FromResult("(missing directory: " + path + ")");
        }

        var matcher = CompileGlobRegex(pattern.Replace('\\', '/').Trim());
        var limit = Math.Clamp(maxResults, 1, 500);
        var results = new List<string>();
        var truncated = false;

        foreach (var file in EnumerateSafeFiles(root, searchRoot))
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
            _toolOutcome = ToolOutcome.Skipped;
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
        if (File.Exists(target))
        {
            files = [target];
        }
        else if (Directory.Exists(target))
        {
            files = EnumerateSafeFiles(root, target);
        }
        else
        {
            _toolOutcome = ToolOutcome.Skipped;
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
                if (!info.Exists || info.Length > MaxGrepFileBytes)
                {
                    continue;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (LooksBinary(file))
            {
                continue;
            }

            try
            {
                using var reader = new StreamReader(file);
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
                continue;
            }

            if (truncated)
            {
                break;
            }
        }

        if (matches == 0)
        {
            return Task.FromResult("(no matches found)");
        }

        if (truncated)
        {
            sb.Append($"(truncated at {matches} matches)");
        }

        return Task.FromResult(sb.ToString().TrimEnd());
    }

    private IEnumerable<string> EnumerateSafeFiles(string workspaceRoot, string startDirectory)
    {
        var stack = new Stack<string>();
        stack.Push(startDirectory);

        while (stack.Count > 0)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            string[] entries;
            try
            {
                entries = Directory.GetFileSystemEntries(dir);
                Array.Sort(entries, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var subdirs = new List<string>();
            foreach (var entry in entries)
            {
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

    private static bool LooksBinary(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> buffer = stackalloc byte[512];
            var read = stream.Read(buffer);
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] == 0)
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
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
