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

public enum WorkspaceReviewIssue
{
    None, SnapshotMissing, SnapshotUnreadable, SnapshotInvalid, FirstTurnMismatch,
    CurrentScanIncomplete, CurrentScanLimit, WorkspaceMismatch, BackgroundCommand
}

public sealed record WorkspaceReview(bool BaselineKnown, bool Partial, int? ExistingRecorded, WorkspaceDelta[] Changes)
{
    public static WorkspaceReview Unavailable { get; } = new(false, true, null, []);

    public bool RequiresApproval { get; init; } = true;
    internal WorkspaceAudit? Audit { get; init; }
    public bool SnapshotRecovered { get; init; }
    public bool SnapshotPending { get; init; }
    public WorkspaceReviewIssue Issue { get; init; }
}

/// <summary>Keep text in memory only. Restored digests can show a change without inventing a patch.</summary>
internal sealed class WorkspaceReviews(string dataDirectory, TimeProvider? clock = null, Action? fileRead = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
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
    // Cache state stays out of the on-disk schema. A failed save must keep the
    // captured bytes, never take a new baseline from an already edited tree.
    private sealed record CachedStart(Snapshot Value, bool Pending);
    private readonly Dictionary<string, CachedStart> _starts = [];
    private readonly string _snapshotDirectory = Path.Combine(Path.GetFullPath(dataDirectory), "workspace-snapshots");

    internal void Forget(string id)
    {
        lock (_starts)
        {
            _starts.Remove(id);
            var path = SnapshotPath(id);
            TryDelete(path);
            TryDelete(RecoveryPath(path));
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal void Start(string id, string workspace, string? firstTurnId = null) =>
        Prepare(workspace)(id, firstTurnId);

    // Capture without the Host gate. Only the winner of start validation may
    // publish this baseline; a racing start cannot invalidate an active Turn.
    internal Action<string, string?> Prepare(string workspace)
    {
        var captured = Capture(workspace, out _);
        return (id, firstTurnId) =>
        {
            Forget(id);
            if (captured == null) return;
            var snapshot = captured with { FirstTurnId = firstTurnId };
            lock (_starts) Remember(id, new(snapshot, !Persist(id, snapshot)));
        };
    }

    // All publication, invalidation and cache replacement is serialized on
    // _starts. In particular a late read cannot repopulate a forgotten Turn.
    private void Remember(string id, CachedStart start)
    {
        if (_starts.Count >= SnapshotCountLimit && !_starts.ContainsKey(id))
        {
            var oldest = _starts.Keys.First();
            var entry = _starts[oldest];
            if (entry.Pending && !Persist(oldest, entry.Value))
            {
                // Prefer evicting a recoverable baseline if storage is still unavailable.
                oldest = _starts.FirstOrDefault(pair => !pair.Value.Pending).Key ?? oldest;
            }
            _starts.Remove(oldest);
        }
        _starts[id] = start;
    }

    internal void FlushPending()
    {
        lock (_starts)
        {
            foreach (var (id, entry) in _starts.ToArray())
                if (entry.Pending && Persist(id, entry.Value))
                    _starts[id] = entry with { Pending = false };
        }
    }

    private static bool Inaccessible(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException;

    private Snapshot? Capture(string workspace, out WorkspaceReviewIssue issue, CancellationToken token = default)
    {
        issue = WorkspaceReviewIssue.CurrentScanIncomplete;
        if (!Path.IsPathFullyQualified(workspace) || workspace.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        try
        {
            var root = ScopedPath.CanonicalDirectory(workspace);
            if (!Directory.Exists(root) || Paths.Equals(root, Path.GetPathRoot(root)) ||
                Paths.Equals(root, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ||
                Paths.Equals(root, dataDirectory)) return null;
            using var scan = WorkspaceCoordinator.Local.TryScan(root);
            if (scan == null)
            {
                issue = WorkspaceReviewIssue.BackgroundCommand;
                return null;
            }
            var stamp = _clock.GetTimestamp();
            var result = new Snapshot(root, new(Paths), new(Paths), new(Paths), RootIdentity: Identity(root));
            var pending = new Stack<string>();
            var observed = new List<(string Path, bool Directory, WorkspaceFileIdentity.Observation Version)>();
            pending.Push(root);
            int entries = 0, bytes = 0;
            while (pending.TryPop(out var dir))
            {
                if (ScopedPath.CanonicalDirectory(dir) != dir) return null;
                observed.Add((dir, true, WorkspaceFileIdentity.ObservePath(dir, directory: true)));
                foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    // Never present an interrupted enumeration as evidence that a path was deleted.
                    token.ThrowIfCancellationRequested();
                    if (scan.Interrupted)
                    {
                        issue = WorkspaceReviewIssue.BackgroundCommand;
                        return null;
                    }
                    if (++entries > 2000 || (long)_clock.GetElapsedTime(stamp).TotalMilliseconds > 350)
                    {
                        issue = WorkspaceReviewIssue.CurrentScanLimit;
                        return null;
                    }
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
                    if (!Paths.Equals(full, entry.FullName)) return null;
                    if (entry is DirectoryInfo) { pending.Push(full); continue; }
                    if (entry is not FileInfo file || file.Length > FileLimit || bytes + file.Length > 8 * 1024 * 1024 ||
                        !WorkspaceFileIdentity.IsRegularFile(full))
                    {
                        result.Omitted.Add(path);
                        continue;
                    }
                    try
                    {
                        var version = WorkspaceFileIdentity.ObservePath(full);
                        if (version.Identity.Links != 1) { result.Omitted.Add(path); continue; }
                        if (version.Size != file.Length || version.Size < 0 || version.Size > FileLimit) return null;
                        var data = new byte[version.Size];
                        using (var stream = WorkspaceFileIdentity.OpenSample(full, asynchronous: false))
                        {
                            if (!version.StillOpenVersion(stream.SafeFileHandle)) return null;
                            stream.ReadExactly(data);
                            fileRead?.Invoke();
                            if (!version.StillOpenVersion(stream.SafeFileHandle)) return null;
                        }
                        if (ScopedPath.Resolve(root, path) != full) return null;
                        observed.Add((full, false, version));
                        bytes += data.Length;
                        if (data.Contains((byte)0)) { result.Omitted.Add(path); continue; }
                        result.Files.Add(path, Utf8.GetString(data));
                        result.Versions![path] = Convert.ToHexString(SHA256.HashData(data));
                    }
                    catch (DecoderFallbackException) { result.Omitted.Add(path); }
                }
            }
            foreach (var entry in observed)
            {
                token.ThrowIfCancellationRequested();
                if (scan.Interrupted)
                {
                    issue = WorkspaceReviewIssue.BackgroundCommand;
                    return null;
                }
                if ((long)_clock.GetElapsedTime(stamp).TotalMilliseconds > 350)
                {
                    issue = WorkspaceReviewIssue.CurrentScanLimit;
                    return null;
                }
                if (!entry.Version.StillAtPath(entry.Path, entry.Directory)) return null;
            }
            if (result.RootIdentity != Identity(root)) return null;
            if (!scan.Finish())
            {
                issue = WorkspaceReviewIssue.BackgroundCommand;
                return null;
            }
            issue = WorkspaceReviewIssue.None;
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

    internal WorkspaceAudit Audit(Janus.Ahp.Session session,string currentTurn,IReadOnlyDictionary<string,string> edits,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var history=new Dictionary<string,string?>(Paths);
        foreach (var turn in session.Turns)
        {
            if (turn.PreviousWorkspaceOrNull!=null && turn.PreviousWorkspaceOrNull!=session.Workspace) continue;
            var versions = turn.Items.OfType<Janus.Ahp.Item.ToolCall>()
                .Where(c => c.server == CheckResult.Server && c.name == "EditVersion" && c.status.IsCompleted &&
                    c.arguments.Length == 64 && c.arguments.All(char.IsAsciiHexDigit))
                .ToDictionary(c => c.id, c => c.arguments, StringComparer.Ordinal);
            foreach (var item in turn.Items)
            {
                if (item is Janus.Ahp.Item.FileChange f && f.status.IsApplied)
                    history[f.path.Replace('\\','/')] = versions.GetValueOrDefault(f.id + ":digest");
                if (item is Janus.Ahp.Item.ToolCall { server:CheckResult.Server,name:"Workspace" } c &&
                    c.id==turn.Id+":workspace" && c.status.IsCompleted)
                {
                    try
                    {
                        var audit=JsonSerializer.Deserialize<WorkspaceAudit>(c.arguments);
                        foreach (var row in audit?.Entries ?? [])
                            if (row is { ThisTurn:true,Edited.Length:64,Path:not null } && history.ContainsKey(row.Path))
                                history[row.Path]=row.Edited;
                    }
                    catch (JsonException) { }
                }
            }
        }
        foreach (var (path,digest) in edits) history[path]=digest;
        var first=session.Turns.FirstOrDefault()?.Id ?? currentTurn;
        return Review(session.Id,session.Workspace,history.Keys,first,history,edits,token).Audit ??
            new(false,true,0,edits.Count,[]);
    }

    public WorkspaceReview Review(string id, string workspace, IEnumerable<string> recorded, string? firstTurnId = null,
        IReadOnlyDictionary<string,string?>? versions=null,IReadOnlyDictionary<string,string>? edits=null,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var existing = versions==null ? CountExisting(workspace, recorded) : null;
        var issue = WorkspaceReviewIssue.None;
        CachedStart? cached;
        lock (_starts)
        {
            if (!_starts.TryGetValue(id, out cached))
            {
                if (Load(id, firstTurnId, out issue) is { } loaded)
                {
                    cached = new(loaded, false);
                    Remember(id, cached);
                }
            }
            else if (cached.Pending && cached.Value.FirstTurnId == firstTurnId && Persist(id, cached.Value))
                _starts[id] = cached = cached with { Pending = false };
        }
        if (cached == null) return new(false, true, existing, []) { Issue = issue };
        var start = cached.Value;
        if (start.FirstTurnId != firstTurnId)
            return new(false, true, existing, []) { Issue = WorkspaceReviewIssue.FirstTurnMismatch };
        var current = Capture(workspace, out issue, token);
        if (current == null || !Paths.Equals(start.Root, current.Root) ||
            start.RootIdentity != null && start.RootIdentity != current.RootIdentity)
            return new(false, true, existing, [])
            {
                Issue = current == null ? issue : WorkspaceReviewIssue.WorkspaceMismatch,
                SnapshotRecovered = start.Recovered,
                SnapshotPending = cached.Pending
            };

        var recordedPaths = recorded
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Replace('\\', '/'))
            .ToHashSet(Paths);
        var changes = new List<WorkspaceDelta>();
        var partial = start.Omitted.Count > 0 || current.Omitted.Count > 0 || start.OmittedDigests is { Count: > 0 };
        var chars = 0;
        foreach (var path in start.Versions!.Keys.Union(current.Files.Keys, Paths).Order(Paths))
        {
            token.ThrowIfCancellationRequested();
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
        List<DiskEntry> rows=[];
        if (versions!=null)
        {
            foreach (var (path,digest) in versions.OrderByDescending(p=>edits?.ContainsKey(p.Key)==true))
            {
                token.ThrowIfCancellationRequested();
                var key=path.Replace('/',Path.DirectorySeparatorChar);
                if (rows.Count>=200 || !CheckResult.ValidInputs([path]) ||
                    VerificationInputs.PrivatePath(path) || path.Split('/').Any(s=>s.StartsWith('.') ||
                        s.ToLowerInvariant() is "bin" or "obj" or "node_modules") ||
                    OmittedAtStart(start,key) || OmittedAtStart(current,key)) { partial=true; continue; }
                var now=current.Versions!.GetValueOrDefault(key);
                var state=now==null ? "已删除" : digest==null ? "缺少编辑版本" : now==digest ? "与末次编辑一致" :
                    start.Versions.GetValueOrDefault(key)==now ? "已还原至起点" : "编辑后内容已变";
                rows.Add(new(path,state,digest,now,edits?.ContainsKey(path)==true));
            }
            foreach (var delta in changes.Where(d=>!d.RecordedPath))
            {
                if (rows.Count>=200 || delta.Path.Length>256 || delta.Path.Any(char.IsControl)) { partial=true; continue; }
                rows.Add(new(delta.Path,delta.Kind=="deleted" ? "已删除" : "仅磁盘发现",null,delta.Version,false));
            }
        }
        return new WorkspaceReview(
            true,
            partial,
            existing,
            changes.ToArray())
        {
            RequiresApproval = partial || changes.Any(change => change.RequiresApproval),
            Audit = versions==null ? null : new(true,partial,changes.Count,edits?.Count ?? 0,[..rows]),
            SnapshotRecovered = start.Recovered,
            SnapshotPending = cached.Pending
        };
    }

    private string SnapshotPath(string id)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
        return Path.Combine(_snapshotDirectory, hash + ".json");
    }

    private static string RecoveryPath(string path) => Path.ChangeExtension(path, ".recovery");

    private bool Persist(string id, Snapshot snapshot)
    {
        string? staged = null;
        try
        {
            Directory.CreateDirectory(_snapshotDirectory);
            var path = SnapshotPath(id);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            // Do not persist the contents of unrelated files or the names of
            // omitted entries (which can themselves be sensitive).
            var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot with
            {
                Files = new(Paths), Omitted = new(Paths), DigestsOnly = true,
                OmittedDigests = snapshot.Omitted.Select(PathDigest).ToHashSet()
            });
            // Keep the writer open across the rename. A competing reader must
            // not acquire a non-delete-sharing handle to the staged file.
            using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.Delete);
            staged = temporary;
            output.Write(bytes);
            output.Flush(flushToDisk: true);
            try
            {
                File.Move(temporary, path, true);
            }
            catch (Exception ex) when (snapshot.FirstTurnId != null && ex is IOException or UnauthorizedAccessException)
            {
                // The previous generation may still be open without delete
                // sharing. Publish the same complete bytes at a reserved name.
                File.Move(temporary, RecoveryPath(path), true);
            }
            staged = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
        finally
        {
            if (staged != null) TryDelete(staged);
        }
    }

    private Snapshot? Load(string id, string? firstTurnId, out WorkspaceReviewIssue issue)
    {
        var path = SnapshotPath(id);
        var primary = ReadSnapshot(path, out issue);
        if (primary != null)
        {
            if (primary.FirstTurnId == firstTurnId) return primary;
            issue = WorkspaceReviewIssue.FirstTurnMismatch;
        }
        if (firstTurnId == null) return null;
        var recovery = ReadSnapshot(RecoveryPath(path), out var recoveryIssue);
        if (recovery != null)
        {
            if (!recovery.DigestsOnly) issue = WorkspaceReviewIssue.SnapshotInvalid;
            else if (recovery.FirstTurnId != firstTurnId) issue = WorkspaceReviewIssue.FirstTurnMismatch;
            else return recovery;
        }
        else if (issue == WorkspaceReviewIssue.SnapshotMissing) issue = recoveryIssue;
        return null;
    }

    private static Snapshot? ReadSnapshot(string path, out WorkspaceReviewIssue issue)
    {
        issue = WorkspaceReviewIssue.SnapshotInvalid;
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length > SnapshotCharsLimit * 6L) return null;
            using var reader = new StreamReader(input);
            var snapshot = JsonSerializer.Deserialize<Snapshot>(reader.ReadToEnd());
            if (snapshot is null || string.IsNullOrWhiteSpace(snapshot.Root) || snapshot.Files == null || snapshot.Omitted == null) return null;
            if (snapshot.DigestsOnly && (snapshot.Versions == null || snapshot.OmittedDigests == null ||
                snapshot.Files.Count > 0 || snapshot.RootIdentity == null)) return null;
            var versions = snapshot.Versions ?? snapshot.Files.ToDictionary(k=>k.Key,v=>Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(v.Value))));
            if (versions.Count > 2000 || versions.Any(pair=>pair.Value is not {Length:64} || !pair.Value.All(char.IsAsciiHexDigit)
                || string.IsNullOrWhiteSpace(pair.Key) || Path.IsPathRooted(pair.Key)
                || pair.Key.Split(['/', '\\']).Any(s=>s is "." or ".." or ""))) return null;
            var restored = snapshot with { Files = new(snapshot.Files,Paths), Omitted = new(snapshot.Omitted,Paths),
                Versions = new(versions,Paths), Recovered = true };
            issue = WorkspaceReviewIssue.None;
            return restored;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            issue = WorkspaceReviewIssue.SnapshotMissing;
            return null;
        }
        catch (Exception ex) when (Inaccessible(ex) || ex is JsonException)
        {
            if (ex is IOException or UnauthorizedAccessException) issue = WorkspaceReviewIssue.SnapshotUnreadable;
            return null;
        }
    }
}
