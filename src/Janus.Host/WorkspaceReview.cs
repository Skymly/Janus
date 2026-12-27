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
    public bool RecordedPath { get; init; }
    public string Version { get; init; } = "";
    public bool RequiresApproval => Attribution == "unattributed";
}

public sealed record WorkspaceReview(bool BaselineKnown, bool Partial, int? ExistingRecorded, WorkspaceDelta[] Changes)
{
    public static WorkspaceReview Unavailable { get; } = new(false, true, null, []);

    public bool RequiresApproval { get; init; } = true;
    public bool SnapshotRecovered { get; init; }
}

/// <summary>Keep text in memory only. Restored digests can show a change without inventing a patch.</summary>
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
        Dictionary<string, string>? Versions = null,
        bool DigestsOnly = false, bool Recovered = false, HashSet<string>? OmittedDigests = null,
        string? RootIdentity = null, string? FirstTurnId = null);

    private static string PathDigest(string path) =>
        Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path)));

    private static bool OmittedAtStart(Snapshot start, string path)
    {
        for (string? part = path; !string.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
            if (start.Omitted.Contains(part) || start.OmittedDigests?.Contains(PathDigest(part)) == true) return true;
        return false;
    }

    private static string Identity(string root)
    {
        var id = WorkspaceFileIdentity.DirectoryId(root);
        return FormattableString.Invariant($"{id.Volume}:{id.File}:{id.High}");
    }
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

    internal void Start(string id, string workspace, string? firstTurnId = null)
    {
        Forget(id);
        if (Capture(workspace) is not { } captured) return;
        var snapshot = captured with { FirstTurnId = firstTurnId };
        lock (_starts)
        {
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
            var result = new Snapshot(root, new(Paths), new(Paths), new(Paths), RootIdentity: Identity(root));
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
                        entry.Name.ToLowerInvariant() is "node_modules" or "bin" or "obj" ||
                        VerificationInputs.PrivateName(entry.Name))
                    {
                        result.Omitted.Add(path);
                        continue;
                    }
                    var full = ScopedPath.Resolve(root, path);
                    if (entry is DirectoryInfo) { pending.Push(full); continue; }
                    if (entry is not FileInfo file || file.Length > FileLimit || bytes + file.Length > 8 * 1024 * 1024 ||
                        !WorkspaceFileIdentity.IsRegularFile(full))
                    {
                        result.Omitted.Add(path);
                        continue;
                    }
                    try
                    {
                        using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
                        var identity = WorkspaceFileIdentity.Read(stream.SafeFileHandle);
                        if (identity.Links != 1) { result.Omitted.Add(path); continue; }
                        if (stream.Length != file.Length || stream.Length > FileLimit) return null;
                        var data = new byte[stream.Length];
                        stream.ReadExactly(data);
                        if (!identity.StillNamed(full) || identity != WorkspaceFileIdentity.Read(stream.SafeFileHandle) ||
                            stream.Position != stream.Length || ScopedPath.Resolve(root,path) != full) return null;
                        bytes += data.Length;
                        if (data.Contains((byte)0)) { result.Omitted.Add(path); continue; }
                        result.Files.Add(path, Utf8.GetString(data));
                        result.Versions![path] = Convert.ToHexString(SHA256.HashData(data));
                    }
                    catch (DecoderFallbackException) { result.Omitted.Add(path); }
                }
            }
            return result.RootIdentity == Identity(root) ? result : null;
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

    public WorkspaceReview Review(string id, string workspace, IEnumerable<string> recorded, string? firstTurnId = null)
    {
        var existing = CountExisting(workspace, recorded);
        Snapshot? start;
        lock (_starts) _starts.TryGetValue(id, out start);
        if (start is null && (start = Load(id)) is not null)
        {
            lock (_starts)
            {
                if (_starts.Count >= SnapshotCountLimit) _starts.Remove(_starts.Keys.First());
                _starts[id] = start;
            }
        }
        if (start is null || start.FirstTurnId != firstTurnId || Capture(workspace) is not { } current || !Paths.Equals(start.Root, current.Root) ||
            start.RootIdentity != null && start.RootIdentity != current.RootIdentity)
            return new(false, true, existing, []);

        var recordedPaths = recorded
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Replace('\\', '/'))
            .ToHashSet(Paths);
        var changes = new List<WorkspaceDelta>();
        var partial = start.Omitted.Count > 0 || current.Omitted.Count > 0 || start.OmittedDigests is { Count: > 0 };
        var chars = 0;
        foreach (var path in start.Versions!.Keys.Union(current.Files.Keys, Paths).Order(Paths))
        {
            if (OmittedAtStart(start,path) || OmittedAtStart(current,path)) continue;
            start.Files.TryGetValue(path, out var before);
            current.Files.TryGetValue(path, out var after);
            var existed = start.Versions.TryGetValue(path,out var previous);
            if (existed && current.Versions!.TryGetValue(path,out var now) && previous == now) continue;
            if (changes.Count >= 200 || chars >= 512 * 1024) { partial = true; break; }
            var label = path.Replace(Path.DirectorySeparatorChar, '/');
            var version = current.Versions!.GetValueOrDefault(path,"missing");
            if (existed && start.DigestsOnly)
            {
                partial = true;
                changes.Add(new WorkspaceDelta(label, after == null ? "deleted" : "modified", "", 0, 0)
                    { RecordedPath=recordedPaths.Contains(label), Version=version });
                continue;
            }
            var diff = UnifiedDiff.Build(label, before, after ?? "");
            var patch = diff.Patch;
            if (after is null && patch.Length > 0)
                patch = patch.Replace("+++ b/" + label + "\n", "+++ /dev/null\n", StringComparison.Ordinal);
            if (patch.Length == 0 || diff.Truncated) partial = true;
            chars += patch.Length;
            changes.Add(new WorkspaceDelta(
                label,
                before is null ? "added" : after is null ? "deleted" : "modified",
                patch,
                diff.Added,
                diff.Removed)
            {
                RecordedPath = recordedPaths.Contains(label),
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
            SnapshotRecovered = start.Recovered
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
            // Do not persist the contents of unrelated files or the names of
            // omitted entries (which can themselves be sensitive).
            File.WriteAllText(temporary, JsonSerializer.Serialize(snapshot with
            {
                Files = new(Paths), Omitted = new(Paths), DigestsOnly = true,
                OmittedDigests = snapshot.Omitted.Select(PathDigest).ToHashSet()
            }));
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
            if (!File.Exists(path) || new FileInfo(path).Length > SnapshotCharsLimit * 6L) return null;
            var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path));
            if (snapshot is null || string.IsNullOrWhiteSpace(snapshot.Root) || snapshot.Files == null || snapshot.Omitted == null) return null;
            if (snapshot.DigestsOnly && (snapshot.Versions == null || snapshot.OmittedDigests == null ||
                snapshot.Files.Count > 0 || snapshot.RootIdentity == null)) return null;
            var versions = snapshot.Versions ?? snapshot.Files.ToDictionary(k=>k.Key,v=>Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(v.Value))));
            if (versions.Count > 2000 || versions.Any(pair=>pair.Value is not {Length:64} || !pair.Value.All(char.IsAsciiHexDigit)
                || string.IsNullOrWhiteSpace(pair.Key) || Path.IsPathRooted(pair.Key)
                || pair.Key.Split(['/', '\\']).Any(s=>s is "." or ".." or ""))) return null;
            return snapshot with { Files = new(snapshot.Files,Paths), Omitted = new(snapshot.Omitted,Paths),
                Versions = new(versions,Paths), Recovered = true };
        }
        catch (Exception ex) when (Inaccessible(ex) || ex is JsonException)
        {
            return null;
        }
    }
}
