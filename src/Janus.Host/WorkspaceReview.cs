using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Janus.Runtime;
using ScopedPath = Janus.Runtime.WorkspacePath;

namespace Janus.Host;

public sealed record WorkspaceDelta(string Path, string Kind, string Patch, int Added, int Removed)
{
    public string Attribution { get; init; } = "unattributed";
    public string Version { get; init; } = "";
    public bool RequiresApproval => Attribution == "unattributed";
}

public sealed record WorkspaceReview(bool BaselineKnown, bool Partial, int? ExistingRecorded, WorkspaceDelta[] Changes)
{
    public static WorkspaceReview Unavailable { get; } = new(false, true, null, []);

    public bool RequiresApproval { get; init; } = true;
    public bool SnapshotRecovered { get; init; }
}

/// <summary>Process-local, bounded comparisons. No Git, commands, persisted file bodies or actor inference.</summary>
internal sealed class WorkspaceReviews(string dataDirectory)
{
    private const int FileLimit = 128 * 1024;
    private const int SnapshotCountLimit = 4;
    private const int SnapshotCharsLimit = 8 * 1024 * 1024;
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private sealed record Snapshot(
        string Root,
        Dictionary<string, string> Files,
        HashSet<string> Omitted,
        Dictionary<string, string>? Versions = null);
    private readonly Dictionary<string, Snapshot> _starts = [];
    private readonly string _snapshotDirectory = Path.Combine(Path.GetFullPath(dataDirectory), "workspace-snapshots");

    internal void Forget(string id)
    {
        lock (_starts) _starts.Remove(id);
        try
        {
            File.Delete(SnapshotPath(id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal void Start(string id, string workspace)
    {
        var snapshot = Capture(workspace);
        lock (_starts)
        {
            _starts.Remove(id);
            if (snapshot is null) return;
            if (_starts.Count >= SnapshotCountLimit) _starts.Remove(_starts.Keys.First());
            _starts.Add(id, snapshot);
        }
        Persist(id, snapshot);
    }

    private static bool Inaccessible(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException;

    private Snapshot? Capture(string workspace)
    {
        if (!Path.IsPathFullyQualified(workspace) || workspace.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        try
        {
            var root = ScopedPath.CanonicalDirectory(workspace);
            if (!Directory.Exists(root) || Paths.Equals(root, Path.GetPathRoot(root)) ||
                Paths.Equals(root, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ||
                Paths.Equals(root, dataDirectory)) return null;
            var stamp = Stopwatch.StartNew();
            var result = new Snapshot(root, new(Paths), new(Paths), new(Paths));
            var pending = new Stack<string>();
            pending.Push(root);
            int entries = 0, bytes = 0;
            while (pending.TryPop(out var dir))
            {
                foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    // Never present an interrupted enumeration as evidence that a path was deleted.
                    if (++entries > 2000 || stamp.ElapsedMilliseconds > 350) return null;
                    var path = Path.GetRelativePath(root, entry.FullName);
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || entry.Name.StartsWith('.') ||
                        Paths.Equals(entry.FullName, dataDirectory) ||
                        entry.Name.ToLowerInvariant() is "node_modules" or "bin" or "obj" or "providers.json" or "ahp-token" or "credentials.json"
                        || entry.Name.ToLowerInvariant() is ".env" or "secrets" or "credentials" or "id_rsa"
                        || entry.Extension.ToLowerInvariant() is ".key" or ".pem" or ".pfx" or ".secret" or ".credentials")
                    {
                        result.Omitted.Add(path);
                        continue;
                    }
                    var full = ScopedPath.Resolve(root, path);
                    if (entry is DirectoryInfo) { pending.Push(full); continue; }
                    if (entry is not FileInfo file || file.Length > FileLimit || bytes + file.Length > 8 * 1024 * 1024)
                    {
                        result.Omitted.Add(path);
                        continue;
                    }
                    try
                    {
                        using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
                        if (stream.Length != file.Length) return null;
                        var data = new byte[stream.Length];
                        stream.ReadExactly(data);
                        bytes += data.Length;
                    if (data.Contains((byte)0)) { result.Omitted.Add(path); continue; }
                    result.Files.Add(path, Utf8.GetString(data));
                    result.Versions![path] = Convert.ToHexString(SHA256.HashData(data));
                    }
                    catch (DecoderFallbackException) { result.Omitted.Add(path); }
                }
            }
            return result;
        }
        catch (Exception ex) when (Inaccessible(ex)) { return null; }
    }

    internal static int? CountExisting(string workspace, IEnumerable<string> recorded)
    {
        if (!Path.IsPathFullyQualified(workspace) || workspace.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        try
        {
            if (!Directory.Exists(workspace)) return null;
            int count = 0;
            var seen = new HashSet<string>(Paths);
            foreach (var path in recorded)
            {
                if (!seen.Add(path)) continue;
                if (seen.Count > 2000 || Path.IsPathRooted(path)) return null;
                var full = ScopedPath.Resolve(workspace, path);
                if (File.Exists(full)) count++;
            }
            return count;
        }
        catch (Exception ex) when (Inaccessible(ex)) { return null; }
    }

    public WorkspaceReview Review(string id, string workspace, IEnumerable<string> recorded)
    {
        var existing = CountExisting(workspace, recorded);
        Snapshot? start;
        var recovered = false;
        lock (_starts) _starts.TryGetValue(id, out start);
        if (start is null && (start = Load(id)) is not null)
        {
            lock (_starts) _starts[id] = start;
            recovered = true;
        }
        if (start is null || Capture(workspace) is not { } current || !Paths.Equals(start.Root, current.Root))
            return new(false, true, existing, []);

        var omitted = start.Omitted.Union(current.Omitted, Paths).ToHashSet(Paths);
        var recordedPaths = recorded
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Replace('\\', '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changes = new List<WorkspaceDelta>();
        var partial = omitted.Count > 0;
        var chars = 0;
        foreach (var path in start.Files.Keys.Union(current.Files.Keys, Paths).Order(Paths))
        {
            if (omitted.Contains(path) || omitted.Any(dir => path.StartsWith(dir + Path.DirectorySeparatorChar,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))) continue;
            start.Files.TryGetValue(path, out var before);
            current.Files.TryGetValue(path, out var after);
            if (before == after) continue;
            if (changes.Count >= 200 || chars >= 512 * 1024) { partial = true; break; }
            var label = path.Replace(Path.DirectorySeparatorChar, '/');
            var diff = UnifiedDiff.Build(label, before, after ?? "");
            var patch = diff.Patch;
            if (after is null && patch.Length > 0)
                patch = patch.Replace("+++ b/" + label + "\n", "+++ /dev/null\n", StringComparison.Ordinal);
            if (patch.Length == 0 || patch.EndsWith("(diff truncated)\n",StringComparison.Ordinal)) partial = true;
            chars += patch.Length;
            var attribution = recordedPaths.Contains(label) ? "recorded" : "unattributed";
            var version = current.Versions is not null && current.Versions.TryGetValue(path, out var hash)
                ? hash
                : "missing";
            changes.Add(new WorkspaceDelta(
                label,
                before is null ? "added" : after is null ? "deleted" : "modified",
                patch,
                diff.Added,
                diff.Removed)
            {
                Attribution = attribution,
                Version = version
            });
        }
        return new WorkspaceReview(
            true,
            partial,
            existing,
            changes.ToArray())
        {
            RequiresApproval = partial || changes.Any(change => change.RequiresApproval),
            SnapshotRecovered = recovered
        };
    }

    private string SnapshotPath(string id)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
        return Path.Combine(_snapshotDirectory, hash + ".json");
    }

    private void Persist(string id, Snapshot snapshot)
    {
        try
        {
            Directory.CreateDirectory(_snapshotDirectory);
            var path = SnapshotPath(id);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(snapshot));
            File.Move(temporary, path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }
    }

    private Snapshot? Load(string id)
    {
        try
        {
            var path = SnapshotPath(id);
            if (!File.Exists(path)) return null;
            var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path));
            if (snapshot is null || string.IsNullOrWhiteSpace(snapshot.Root)) return null;
            if (snapshot.Versions is null)
            {
                return snapshot with { Versions = new(Paths) };
            }
            return snapshot;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
