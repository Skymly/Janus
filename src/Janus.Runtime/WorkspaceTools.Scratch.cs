using System.Text;

namespace Janus.Runtime;

public sealed partial class WorkspaceTools
{
    // A new, unpredictable directory and an ownership marker per Turn. No cleanup of paths provided by tools.
    private sealed class TurnDirectory : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("janus-turn-");
        private readonly string _owner = Guid.NewGuid().ToString("N");
        private readonly FileStream _lease;

        public TurnDirectory()
        {
            _lease = new FileStream(Path.Combine(_root.FullName, "." + _owner), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.Read);
        }

        public string Root
        {
            get
            {
                _root.Refresh();
                if (!_root.Exists || _root.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    !File.Exists(_lease.Name)) throw new IOException("Turn directory unavailable.");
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

    private readonly Lazy<TurnDirectory> _scratch = new(() => new());
    private readonly Dictionary<string,string> _created = new(StringComparer.Ordinal);
    internal string ScratchRoot => _scratch.Value.Root;

    private async Task TraceScratch(string tool, string name, int bytes, bool settles = true)
    {
        await EmitToolCallAsync(new ToolCallEvent(_request.ThreadId, _request.TurnId, OperationId + ":scratch",
            "janus.temp", tool, name, CommandExecutionStatus.Completed, $"本轮临时材料 · {bytes} B"), settles);
    }

    public async Task<string> WriteTurnFileAsync(string name, string contents)
    {
        if (_request.WorkMode is { AllowWriteFile: false } or { AllowRunCommand: false } ||
            _request.AllowedWritePaths is { Count: > 0 })
        {
            _toolOutcome = ToolOutcome.Declined;
            return "Turn scratch writes unavailable in this mode.";
        }
        var path = _scratch.Value.Resolve(name);
        var bytes = Encoding.UTF8.GetBytes(contents);
        if (bytes.Length > 65536 || _created.Count >= 64)
        {
            _toolOutcome = ToolOutcome.Failed;
            return "Turn scratch limit exceeded.";
        }
        var approval = await ApproveAsync(new ApprovalContext(ApprovalKind.WriteFile,
            $"Write Turn temp {name} ({bytes.Length} bytes)", ScratchRoot, Path: name), Guid.NewGuid().ToString("N"));
        if (!approval.Allowed)
        {
            _toolOutcome = ToolOutcome.Declined;
            return approval.DenialMessage ?? "Declined.";
        }
        await using (var file = new FileStream(_scratch.Value.Resolve(name), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await file.WriteAsync(bytes, _cancellationToken);
        _created[name] = contents;
        await TraceScratch("WriteTurnFile", name, bytes.Length);
        return "Created JANUS_TURN_TEMP/" + Path.GetFileName(path);
    }

    public Task<string> ReadTurnFileAsync(string name) => ReadScratchAsync(name, true);

    private async Task<string> ReadScratchAsync(string name, bool settles)
    {
        var path = _scratch.Value.Resolve(name);
        if (!_created.TryGetValue(name, out var expected) || new FileInfo(path).Length != Encoding.UTF8.GetByteCount(expected))
            throw new InvalidOperationException("Unknown or changed Turn file.");
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var data = new byte[Encoding.UTF8.GetByteCount(expected)];
        await file.ReadExactlyAsync(data, _cancellationToken);
        if (!data.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(expected)))
            throw new InvalidOperationException("Changed Turn file.");
        await TraceScratch("ReadTurnFile", name, data.Length, settles);
        return expected;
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
