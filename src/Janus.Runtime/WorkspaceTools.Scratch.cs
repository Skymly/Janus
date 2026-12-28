using System.Text;

namespace Janus.Runtime;

public sealed partial class WorkspaceTools
{
    // A new, unpredictable directory and an ownership marker per Turn. No cleanup of paths provided by tools.
    private sealed class TurnDirectory : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("janus-turn-");
        private readonly WorkspaceFileIdentity _directoryId;
        private readonly string _owner = Guid.NewGuid().ToString("N");
        private readonly FileStream _lease;

        public TurnDirectory()
        {
            _directoryId = WorkspaceFileIdentity.DirectoryId(_root.FullName);
            _lease = new FileStream(Path.Combine(_root.FullName, "." + _owner), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.Read);
        }

        public string Root
        {
            get
            {
                _root.Refresh();
                if (!_root.Exists || _root.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    !File.Exists(_lease.Name) || WorkspaceFileIdentity.DirectoryId(_root.FullName) != _directoryId)
                    throw new IOException("Turn directory unavailable.");
                return _root.FullName;
            }
        }

        internal string Resolve(string name)
        {
            if (!CheckResult.Valid(name) || name[0] == '.' || name[^1] == '.' ||
                OperatingSystem.IsWindows() && System.Text.RegularExpressions.Regex.IsMatch(name,
                    @"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new InvalidOperationException("Use a simple Turn file name without directories.");
            var path = Path.Combine(Root, name);
            if (new FileInfo(path).LinkTarget != null || Directory.Exists(path))
                throw new InvalidOperationException("Linked Turn files are not supported.");
            return path;
        }

        public void Dispose()
        {
            try
            {
                var root = Root;
                _lease.Dispose();
                // Directory.Delete does not follow directory reparse points.
                Directory.Delete(root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            finally { _lease.Dispose(); }
        }
    }

    private sealed record TurnFile(WorkspaceFileIdentity Identity, byte[] Bytes)
    {
        public async Task<bool> MatchesAsync(FileStream file, CancellationToken token) =>
            WorkspaceFileIdentity.Read(file.SafeFileHandle) == Identity &&
            await WorkspaceFileVersion.MatchesAsync(file, Bytes, token) &&
            Identity.StillNamed(file.Name) && WorkspaceFileIdentity.Read(file.SafeFileHandle) == Identity;
    }

    private readonly Lazy<TurnDirectory> _scratch = new(() => new());
    private readonly SemaphoreSlim _scratchGate = new(1, 1);
    private readonly Dictionary<string, TurnFile> _created = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    internal string ScratchRoot => _scratch.Value.Root;

    private async Task TraceScratch(string tool, string name, int bytes, bool settles = true, string? detail = null)
    {
        await EmitToolCallAsync(new ToolCallEvent(_request.SessionId, _request.TurnId, OperationId + ":scratch",
            "janus.temp", tool, name, CommandExecutionStatus.Completed, $"本轮临时材料 · {bytes} B" + detail), settles);
    }

    public async Task<string> WriteTurnFileAsync(string name, string contents, bool overwrite = false)
    {
        if (_request.WorkMode is { AllowWriteFile: false } or { AllowRunCommand: false } ||
            _request.AllowedWritePaths is { Count: > 0 })
        {
            _toolOutcome = ToolOutcome.Declined;
            return "Turn scratch writes unavailable in this mode.";
        }

        string Failed(string message)
        {
            _toolOutcome = ToolOutcome.Failed;
            return message;
        }

        const string conflict = "Turn file is unavailable, changed or not owned by this Turn. Use a new name.";
        const string limit = "Turn scratch limit exceeded.";
        if (Encoding.UTF8.GetByteCount(contents) > 65536) return Failed(limit);
        var bytes = Encoding.UTF8.GetBytes(contents);
        (string Verb, string? Detail) result;
        await _scratchGate.WaitAsync(_cancellationToken);
        try
        {
            var path = _scratch.Value.Resolve(name);
            _created.TryGetValue(name, out var previous);
            if (previous == null && (overwrite || File.Exists(path))) return Failed(conflict);
            if (previous == null && _created.Count >= 64) return Failed(limit);
            // Check before asking for approval, then again on the handle used to commit.
            if (previous != null && !await IsCurrentAsync(path, previous)) return Failed(conflict);
            if (previous != null && previous.Bytes.AsSpan().SequenceEqual(bytes))
            {
                result = ("Unchanged", " · 内容未变");
            }
            else
            {
                if (previous != null && !overwrite)
                    return Failed($"Turn file '{name}' already exists. Use overwrite=true to revise it or choose a new name.");
                var action = previous == null ? "Create" : "Update";
                var approval = await ApproveAsync(new ApprovalContext(ApprovalKind.WriteFile,
                    $"{action} Turn temp {name} ({bytes.Length} bytes)", ScratchRoot, Path: name), Guid.NewGuid().ToString("N"));
                if (!approval.Allowed)
                {
                    _toolOutcome = ToolOutcome.Declined;
                    return approval.DenialMessage ?? "Declined.";
                }
                TurnFile? written;
                try { written = await CommitTurnFileAsync(name, previous, bytes); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return Failed("Could not write the Turn file. Check access or use a new name.");
                }
                if (written == null) return Failed(conflict);
                _created[name] = written;
                result = previous == null ? ("Created", null) : ("Updated", " · 已更新");
            }
        }
        finally { _scratchGate.Release(); }

        await TraceScratch("WriteTurnFile", name, bytes.Length, detail: result.Detail);
        return $"{result.Verb} JANUS_TURN_TEMP/{name}";
    }

    private async Task<TurnFile?> CommitTurnFileAsync(string name, TurnFile? previous, byte[] bytes)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        using var pin = WorkspaceFileIdentity.PinDirectory(ScratchRoot);
        var path = _scratch.Value.Resolve(name);
        if (previous == null ? File.Exists(path) : !WorkspaceFileIdentity.IsRegularFile(path)) return null;
        await using var file = new FileStream(path, previous == null ? FileMode.CreateNew : FileMode.Open,
            FileAccess.ReadWrite, FileShare.None, 1, useAsync: true);
        if (previous == null)
        {
            // A newly published name must not be left empty by a racing cancellation.
            await file.WriteAsync(bytes, CancellationToken.None);
        }
        else
        {
            // Bind validation, write and rollback to one handle. Never reopen or truncate by name.
            WorkspaceFileIdentity.LockUnix(file.SafeFileHandle, exclusive: true);
            if (!await previous.MatchesAsync(file, _cancellationToken)) return null;
            _cancellationToken.ThrowIfCancellationRequested();
            await WorkspaceFileVersion.OverwriteAsync(file, previous.Bytes, bytes, mandatoryLock: OperatingSystem.IsWindows());
        }
        var identity = WorkspaceFileIdentity.Read(file.SafeFileHandle);
        if (identity.Links != 1 || !identity.StillNamed(path) ||
            !OperatingSystem.IsWindows() && !await WorkspaceFileVersion.MatchesAsync(file, bytes, CancellationToken.None))
            return null;
        return new(identity, bytes);
    }

    private async Task<bool> IsCurrentAsync(string path, TurnFile expected)
    {
        if (!File.Exists(path) || !WorkspaceFileIdentity.IsRegularFile(path)) return false;
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, useAsync: true);
            return await expected.MatchesAsync(file, _cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public Task<string> ReadTurnFileAsync(string name) => ReadScratchAsync(name, true);

    private async Task<string> ReadScratchAsync(string name, bool settles)
    {
        TurnFile? expected;
        await _scratchGate.WaitAsync(_cancellationToken);
        try
        {
            var path = _scratch.Value.Resolve(name);
            if (!_created.TryGetValue(name, out expected) || !await IsCurrentAsync(path, expected))
                throw new InvalidOperationException("Unknown or changed Turn file.");
        }
        finally { _scratchGate.Release(); }
        await TraceScratch("ReadTurnFile", name, expected.Bytes.Length, settles);
        return Encoding.UTF8.GetString(expected.Bytes);
    }

    public async Task<string> RunTurnFileAsync(string name, string shell, int? timeoutMs = null,
        string? expectedStdout = null, string? checkId = null, string? scope = null, int? expectedChecks = null, string? baseline = null,
        string[]? checkPaths = null)
    {
        string script;
        try { script = await ReadScratchAsync(name, false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return await RejectCommandAsync("RunTurnFile", "Turn file is unavailable or changed.",
                new(expectedStdout, checkId, scope, expectedChecks, baseline, checkPaths));
        }
        return await RunScriptAsync(shell, script, timeoutMs, expectedStdout, checkId, scope, expectedChecks, baseline, checkPaths);
    }
}
