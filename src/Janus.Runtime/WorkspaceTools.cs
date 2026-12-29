using System.ComponentModel;
using System.Text.Json;

namespace Janus.Runtime;

public sealed partial class WorkspaceTools
{
    internal CommandEnvironment EnvironmentInfo { get; init; } = new();
    private readonly TurnRequest _request;
    private readonly ApprovalGate _approvals;
    private readonly Func<RuntimeEvent, Task> _emit;
    private readonly CancellationToken _cancellationToken;
    private readonly IReadOnlyList<IMcpClient> _mcp;
    private readonly WorkspaceToolLimits _limits;
    private readonly IApprovalJudge? _judge;
    private readonly object _fileBaselineLock = new();
    internal VerificationLedger Checks { get; }
    internal TurnTimer Timer { get; }
    internal int DeliverableVersion { get; private set; }
    internal bool HasBackgroundLaunch { get; private set; }
    internal bool HasProcess { get; private set; }
    private bool _externalToolRan;
    internal bool HasShell { get; private set; }
    private bool HasVerificationScope => Checks.HasDelivery || Checks.HasCases || Checks.Open || Checks.HasBehaviors ||
        HasLocalPreviews || PreviewUnavailable || HasBackgroundLaunch;
    internal int InvalidToolCalls { get; set; }
    internal bool GuardDelivery => HasVerificationScope || HasProcess || Reports.HasUnstarted || InvalidToolCalls>0;
    // Keep the verdict about measured checks separate from the scope of the handoff.
    internal bool HandoffNeedsReview => Checks.DeliveryState switch
    {
        "review" => true,
        _ when HasDisplacedTasks || TaskBoardSnapshot.Any(step => step.Status is PlanStepStatus.Blocked or PlanStepStatus.Failed) => true,
        "verified" => false,
        _ => Checks.HasDelivery || Reports.HasUnstarted || HasProcess && !Reports.OnlyZeroExits
    };
    internal bool CanKeepDocumentReply => DeliverableVersion > 0 && !HasVerificationScope && Reports.OnlyZeroExits;
    internal CommandReports Reports { get; } = new();
    // Only set after launching a process with older evidence in scope.
    // Multiple commands in one dispatch share one reconciliation pass.
    internal bool RecheckAfterBatch { get; private set; }

    private readonly Dictionary<string,string> _editedVersions=new(OperatingSystem.IsWindows() ?
        StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    internal WorkspaceAudit? Audit { get; private set; }

    internal async Task ReconcileDiskAsync()
    {
        if (_request.AuditWorkspace==null || Audit!=null ||
            Checks.Version==0 && !HasProcess && !HasBackgroundLaunch && !_externalToolRan) return;
        Audit=_request.AuditWorkspace(_editedVersions,_cancellationToken);
        // An external read may be the only operation in a Turn. Avoid adding
        // an unrelated tool result when no workspace change was observed.
        if (DeliverableVersion==0 && !HasProcess && !HasBackgroundLaunch && Audit is { Known:true,Net:0,Entries.Length:0 }) return;
        await EmitToolCallAsync(new ToolCallEvent(_request.SessionId,_request.TurnId,_request.TurnId+":workspace",
            CheckResult.Server,"Workspace",JsonSerializer.Serialize(Audit),CommandExecutionStatus.Completed,
            Audit.Summary),settles:false);
    }

    private void TrackEdit(string path, string? before, string after)
    {
        if (before == after) return;
        DeliverableVersion++;
        Checks.Edited(path);
        ObservePath(path,edited:true);
    }
    private readonly Dictionary<string, (string? Baseline, string Last, bool Rebased)> _turnFileBaselines =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public WorkspaceTools(
        TurnRequest request,
        ApprovalGate approvals,
        Func<RuntimeEvent, Task> emit,
        CancellationToken cancellationToken,
        IReadOnlyList<IMcpClient>? mcp = null,
        WorkspaceToolLimits? limits = null,
        IApprovalJudge? judge = null)
    {
        _request = request;
        Timer = new(request.Clock);
        Checks = request.InitialChecks ?? new();
        Checks.VisionDisabled = request.VisionMode == VisionSelection.Disabled;
        Checks.VisionUnavailable = request.Vision == null ? VisionUnavailable :
            request.WorkMode is { AllowRunCommand:false } or { AllowWriteFile:false } || request.AllowedWritePaths is { Count: > 0 }
            ? "当前模式或写入范围不支持采集 Avalonia 窗口。" : null;
        _approvals = approvals;
        _emit = emit;
        _cancellationToken = cancellationToken;
        _mcp = mcp ?? [];
        _limits = limits ?? WorkspaceToolLimits.FromEnvironment();
        _judge = judge ?? request.ApprovalJudge;
        InitializeTaskBoard(request.InitialTasks, request.InitialTaskTitle);
    }

    public Task<string> CallMcpAsync(string server, string name, string text) =>
        CallMcpAsync(server, name, JsonSerializer.SerializeToElement(new { text }));

    public Task<string> CallMcpAsync(string server, string name, JsonElement arguments) =>
        CallMcpAsync(server, name, arguments, null);

    internal Task<string> CallMcpAsync(McpBinding binding, JsonElement arguments) =>
        CallMcpAsync(binding.Server, binding.Name, arguments, binding);

    private async Task<string> CallMcpAsync(string server, string name, JsonElement arguments, McpBinding? binding) =>
        (await InvokeMcpAsync(server, name, arguments, binding, structured: false)).Text;

    internal async Task<McpToolResult> CallMcpToolAsync(McpBinding binding, JsonElement arguments, Func<string, string> redact) =>
        (await InvokeMcpAsync(binding.Server, binding.Name, arguments, binding, structured: true, redact)).Result!;

    private async Task<(string Text, McpToolResult? Result)> InvokeMcpAsync(
        string server, string name, JsonElement arguments, McpBinding? binding, bool structured, Func<string, string>? redact = null)
    {
        var client = binding?.Client ?? _mcp.LastOrDefault(client => client.ServerName == server);
        string Redact(string value)
        {
            var safe = client?.Redact(value) ?? value;
            return redact is null ? safe : redact(safe);
        }
        var projection = McpCallProjection.Create(arguments, Redact);
        var safeServer = Redact(server);
        var safeName = Redact(name);
        var text = projection.Arguments;
        var approvalId = Guid.NewGuid().ToString("N");
        var itemId = approvalId + ":mcp";
        var ctx = new ApprovalContext(
            ApprovalKind.McpTool,
            "MCP " + safeServer + "/" + safeName,
            _request.Workspace,
            Server: safeServer,
            ToolName: safeName,
            Arguments: text);
        var (allowed, denial) = await ApproveAsync(ctx, approvalId);
        if (!allowed)
        {
            _toolOutcome = ToolOutcome.Declined;
            await EmitToolCallAsync(new ToolCallEvent(
                _request.SessionId, _request.TurnId, itemId, safeServer, safeName, text, CommandExecutionStatus.Declined, projection.Output(denial ?? string.Empty)));
            var message = denial ?? "User declined the MCP tool.";
            return (message, McpToolResult.Text(message, isError: true));
        }

        try
        {
            _externalToolRan=true;
            var result = structured ? await binding!.Client.CallToolAsync(name, arguments, _cancellationToken) : null;
            var output = result?.Output ?? await (binding is null
                ? McpCatalog.CallAsync(_mcp, server, name, arguments, _cancellationToken)
                : binding.Client.CallAsync(name, arguments, _cancellationToken));
            if (structured) _cancellationToken.ThrowIfCancellationRequested();
            var projected = result is null ? null : projection.Result(result);
            var failed = result?.IsError == true;
            if (failed) _toolOutcome = ToolOutcome.Failed;
            await EmitToolCallAsync(new ToolCallEvent(
                _request.SessionId, _request.TurnId, itemId, safeServer, safeName, text,
                failed ? CommandExecutionStatus.Failed : CommandExecutionStatus.Completed, projection.Output(output)));
            return (output, projected);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_cancellationToken.IsCancellationRequested)
        {
            _toolOutcome = ToolOutcome.Failed;
            await EmitToolCallAsync(new ToolCallEvent(
                _request.SessionId, _request.TurnId, itemId, safeServer, safeName, text, CommandExecutionStatus.Failed, projection.Output(ex.Message)));
            var message = projection.ErrorForModel(ex.Message);
            return (McpFunction.Error(message), McpToolResult.Text(message, isError: true));
        }
    }

    public string ReadFile(string path) => ReadText(path, null, null, 0);

    public async Task<string> WriteFileAsync(string path, string contents)
    {
        if (_request.Mode.Name == "coding" && _request.WorkMode is { AllowWriteFile: false })
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "File writes are unavailable in this work mode.";
        }
        var full = WorkspacePath.Resolve(_request.Workspace, path);
        if (!WorkspacePath.IsAllowedWritePath(_request.Workspace, full, _request.AllowedWritePaths))
        {
            _toolOutcome = ToolOutcome.Failed;
            var allowed = string.Join(", ", WorkspacePath.FormatRelativePaths(_request.Workspace,
                WorkspacePath.NormalizeAllowedPaths(_request.Workspace, _request.AllowedWritePaths)));
            return $"Write denied: '{path}' is outside the allowed writable paths ({allowed}).";
        }
        var target = FileTarget(path, full);
        var rules = await ApplyPathRulesAsync(path, target);
        if (rules.Added)
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "Path Rules were loaded. Review them before retrying WriteFile; no file was written.\n" + rules.Text;
        }
        using (await WorkspaceCoordinator.Current.AcquireAsync(full, _cancellationToken).ConfigureAwait(false))
        {
            using var version = await WorkspaceFileVersion.ReadAsync(full, _cancellationToken);
            if (version.HasAliases) return await MultiLinkConflictAsync(path);
            var before = version.Text;
            var stepDiff = UnifiedDiff.Build(target, before, contents);
            var stepPatch = string.IsNullOrEmpty(stepDiff.Patch) ? contents : stepDiff.Patch;
            var approvalId = Guid.NewGuid().ToString("N");
            var ctx = FileApproval(path, target, "Write", stepDiff, before == null);
            var (allowed, denial) = await ApproveAsync(ctx, approvalId);
            if (!allowed)
            {
                _toolOutcome = ToolOutcome.Declined;
                await _emit(new FileChangeEvent(
                    _request.SessionId, _request.TurnId, approvalId + ":file", target, stepPatch, FileChangeStatus.Declined));
                return denial ?? "User declined the write.";
            }

            return await CommitFileAsync(version, path, full, target, contents, approvalId) ?? "Wrote " + path;
        }
    }

    private string FileTarget(string path, string full)
    {
        var root = WorkspacePath.CanonicalDirectory(_request.Workspace);
        if (!WorkspacePath.IsInside(root, full) || WorkspacePath.Resolve(_request.Workspace, path) != full)
            throw new InvalidOperationException("Workspace path changed during resolution.");
        var relative = Path.GetRelativePath(root, full);
        // An NTFS stream can name the default contents of a sensitive file
        // (including a not-yet-created file) under an unrelated extension.
        if (OperatingSystem.IsWindows() && relative.Contains(':'))
            throw new InvalidOperationException("File stream paths are not supported for workspace edits.");
        return OperatingSystem.IsWindows() ? relative.Replace('\\', '/') : relative;
    }

    private Task<string> MultiLinkConflictAsync(string path) => WriteConflictAsync(
        $"Edit failed: write conflict. '{path}' has multiple hard links; modifying it could change other files.");

    private async Task<string> WriteConflictAsync(string failure)
    {
        _toolOutcome = ToolOutcome.Failed;
        if (Checks.Invalidate())
            await EmitToolCallAsync(new ToolCallEvent(_request.SessionId, _request.TurnId, OperationId + ":conflict",
                CheckResult.Server, "WriteConflict", "", CommandExecutionStatus.Failed, "无法确认文件版本，原有检查待复测。"), settles: false);
        return failure;
    }

    private ApprovalContext FileApproval(string path, string target, string verb, UnifiedDiff.DiffResult diff, bool create = false)
    {
        var label = path == target ? path : $"{path} → {target}";
        var summary = create ? $"{verb} {label} (+{diff.Added})" : UnifiedDiff.SummaryLine(verb, label, diff);
        var original = new ApprovalContext(ApprovalKind.WriteFile, summary, _request.Workspace, Path: path);
        return ApprovalRules.IsCatastrophic(original, out _) ? original : original with { Path = target };
    }

    private async Task<string?> CommitFileAsync(WorkspaceFileVersion version, string path, string full, string target,
        string contents, string approvalId)
    {
        string? failure = null;
        try
        {
            if (!await version.TryCommitAsync(_request, path, full, contents, _cancellationToken))
                failure = $"Edit failed: write conflict. '{path}' changed since review. Read the current file and retry.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            failure = $"Edit failed: write conflict or I/O failure for '{path}': {ex.Message} Check the target before retrying.";
        }
        if (failure != null) return await WriteConflictAsync(failure);

        if (version.Text == contents) return null;
        _editedVersions[target.Replace(Path.DirectorySeparatorChar,'/')]=version.WrittenDigest!;
        TrackEdit(target, version.Text, contents);
        var (baseline, rebased) = RecordFileBaseline(full, version.Text, contents);
        var patch = UnifiedDiff.Build(target, baseline, contents).Patch;
        if (rebased) patch = "文件已被外部修改，仅显示此后的变更。\n" + patch;
        await _emit(new FileChangeEvent(
            _request.SessionId, _request.TurnId, approvalId + ":file", target, patch, FileChangeStatus.Applied)
            { WrittenDigest = version.WrittenDigest });
        return null;
    }

    private (string? Baseline, bool Rebased) RecordFileBaseline(string fullPath, string? before, string after)
    {
        lock (_fileBaselineLock)
        {
            // The Changeset is cumulative only over uninterrupted Janus edits.
            // The previous Item still describes edits preceding an external save.
            var prior = _turnFileBaselines.TryGetValue(fullPath, out var previous);
            var baseline = prior && previous.Last == before ? previous.Baseline : before;
            var rebased = prior && (previous.Rebased || previous.Last != before);
            _turnFileBaselines[fullPath] = (baseline, after, rebased);
            return (baseline, rebased);
        }
    }

    public Task<string> RunCommandAsync(string command, int? timeoutMs = null) =>
        ExecuteAsync(command, timeoutMs, null, structured: false);

    internal Task<string> RunCommandToolAsync(string command, int? timeoutMs = null, string? expectedStdout = null, string? checkId = null, string? scope = null, int? expectedChecks = null, string? baseline = null, string[]? checkPaths = null, string[]? checkRoles = null) =>
        ExecuteAsync(command, timeoutMs, null, true, new(expectedStdout, checkId, scope, expectedChecks, baseline, checkPaths, Roles:checkRoles));

    public Task<string> RunProcessAsync(string executable, string[] arguments, int? timeoutMs = null, string? expectedStdout = null, string? checkId = null, string? scope = null, int? expectedChecks = null, string? baseline = null, string[]? checkPaths = null, string[]? checkRoles = null, ProgressContract? progress = null,
        [Description("dotnet build: require checkId, scope, checkPaths; omit expectedChecks, expectedStdout, baseline and progress.")] bool build=false,
        string? artifact=null,bool reuseBuild=false)
    {
        var display = "RunProcess " + JsonSerializer.Serialize(new { executable, arguments });
        var declaration = new CheckDeclaration(expectedStdout, checkId, scope, expectedChecks, baseline, checkPaths,
            Roles:checkRoles,Progress:progress);
        if (BuildEvidence.Options(declaration,build,artifact,reuseBuild) is { } error)
            return RejectCommandAsync("RunProcess",error);
        if (build)
        {
            if (arguments==null || arguments.Any(a=>string.IsNullOrEmpty(a)))
                return RejectCommandAsync("RunProcess build",BuildEvidence.Help);
            return BuildAsync(executable,arguments,display,declaration,artifact,reuseBuild,timeoutMs);
        }
        if (progress!=null)
        {
            display+=" · "+JsonSerializer.Serialize(progress);
            declaration=declaration with { Count=1 };
        }
        if (string.IsNullOrWhiteSpace(executable) || arguments is null || arguments.Any(arg => arg is null))
            return RejectCommandAsync(display, "Invalid executable or arguments.", declaration);
        // With UseShellExecute=false, WorkingDirectory is not the executable lookup directory.
        // Keep bare commands on PATH, never prefer a workspace copy of e.g. dotnet.
        if (!Path.IsPathFullyQualified(executable) && Path.GetFileName(executable) != executable)
        {
            try { executable = WorkspacePath.Resolve(_request.Workspace, executable); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException)
            {
                return RejectCommandAsync(display, e.Message, declaration);
            }
        }
        var start = ProcessStart(executable);
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        CheckResult? producer=null;
        if (declaration!=default && DirectArtifact(executable,arguments) is { } path)
        {
            producer=Checks.Producer(path);
            if (producer==null)
                return RejectCommandAsync(display,"Unverified workspace DLL: first rebuild with build=true, artifact and source checkPaths. For observation only, omit assertions.",declaration);
            if (checkPaths==null)
                return RejectCommandAsync(display,"checkPaths: list the test, source and fixture inputs for this artifact. Build inputs: "+producer.Paths,declaration);
            declaration=IncludeBuildInputs(declaration,producer);
        }
        return ExecuteAsync(display, timeoutMs, start, true, declaration,producer:producer);
    }

    public Task<string> RunScriptAsync(string shell, string script, int? timeoutMs = null, string? expectedStdout = null, string? checkId = null, string? scope = null, int? expectedChecks = null, string? baseline = null, string[]? checkPaths = null, string[]? checkRoles = null)
    {
        var display = $"RunScript [{shell}]\n{script}";
        var declaration = new CheckDeclaration(expectedStdout, checkId, scope, expectedChecks, baseline, checkPaths, Roles:checkRoles);
        if (string.IsNullOrWhiteSpace(script)) return RejectCommandAsync(display, "Empty script.", declaration);
        string[]? args = shell switch
        {
            "powershell" or "pwsh" => ["-NoProfile", "-NonInteractive", "-EncodedCommand",
                // Formatting cmdlets can succeed after a failed native command. Explicit exit still wins.
                Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(
                    "$ErrorActionPreference='Stop'\n" + script + "\nif ($null -ne $LASTEXITCODE) { exit $LASTEXITCODE }"))],
            // text=True in subprocess.run uses the interpreter's default encoding, even for redirected SDK output.
            "python" => ["-X", "utf8", "-c", script],
            "bash" => ["-e", "-o", "pipefail", "-c", script],
            "sh" => ["-e", "-c", script],
            _ => null
        };
        if (args is null || EnvironmentInfo.Interpreter(shell) is not { } executable)
            return RejectCommandAsync(display, $"Unsupported or unavailable shell. Available: {EnvironmentInfo.Available}. Use RunProcess with executable and arguments[] for node.", declaration);
        var start = ProcessStart(executable);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return ExecuteAsync(display, timeoutMs, start, true, declaration);
    }

    private (string Id, CheckResult Run, string Basis)? _pendingCorrection;

    internal async Task<string> ConfirmCheckBaselineAsync(string runId, string baseline)
    {
        if (_pendingCorrection is not { } candidate || candidate.Id != runId || candidate.Basis != baseline ||
            Checks.CorrectionBasis(candidate.Run) != baseline ||
            await new VerificationInputs(_request.Workspace,_cancellationToken).CaptureAsync(candidate.Run.Inputs) != candidate.Run.Stamp)
        {
            _toolOutcome = ToolOutcome.Unverified;
            return "No matching current evidence. Retest with the original command or explicitly corrected baseline.";
        }
        var corrected = candidate.Run with { Basis = baseline };
        var detail = $" · 修正检查基准，复用 {runId}，未重新执行";
        return await RecordCheckAsync(OperationId, corrected, detail);
    }

    private async Task<string> RecordCheckAsync(string id, CheckResult? check, string detail = "")
    {
        if (check is null) return "";
        _pendingCorrection = null;
        // A rejected sensitive dependency cannot be rechecked. Do not copy its
        // name into the ledger or rollout, including on a declined invocation.
        if (check.Inputs?.Any(VerificationInputs.PrivatePath) == true)
            check = check with { Inputs = null, Roles=null, Digests=null, Stamp = null, Complete = false, Passed = [], Points = null,
                Settled = null, Actions = null, Unconfirmed = null, Problem = InputProblem.Private };
        var resolution = Checks.Record(check) + Checks.MappingHints(check) + Checks.RevisionHint(check);
        ObserveFeedback(check);
        var blocked = Checks.BlockedPasses(check);
        var feedback = check.Summary + (blocked.Length > 0 ? blocked : Checks.RetestHint(check)) + resolution + detail;
        var failed = !check.Complete || check.Failed.Length > 0 || check.Excluded is { Length: > 0 } || check.Unobserved != null;
        await EmitToolCallAsync(new ToolCallEvent(_request.SessionId, _request.TurnId, id + ":check",
            CheckResult.Server, "Verification", JsonSerializer.Serialize(check),
            failed || blocked.Length > 0 ? CommandExecutionStatus.Failed : CommandExecutionStatus.Completed,
            feedback), settles: false);
        if ((failed || blocked.Length > 0) && _toolOutcome == ToolOutcome.Completed)
            _toolOutcome = check.Failed.Length > 0 ? ToolOutcome.Failed : ToolOutcome.Unverified;
        return feedback;
    }

    private async Task<InputSample> SampleAsync(string[]? paths, string? id, string? scope)
    {
        var pass = new VerificationInputs(_request.Workspace,_cancellationToken);
        var sample = await pass.SampleAsync(paths);
        if (sample.Stamp == null || id == null || !Checks.NeedsReview) return sample;
        var compared = await Checks.CompareScopesAsync(pass, id, scope ?? "default", sample.Stamp);
        return compared.Length == 0 ? sample : sample with { Compared = compared };
    }

    // Reconcile at evidence boundaries, never in a view or on every model step.
    internal async Task RecheckAsync(bool forCompletion = false, Func<ValueTask>? whileReading = null)
    {
        RecheckAfterBatch = false;
        if (!Checks.HasCases) return;
        var pass = new VerificationInputs(_request.Workspace, _cancellationToken) { WhileReading = whileReading };
        // A stale source stamp alone cannot distinguish deletion, access
        // denial, and edits. Only a stable observation of absence retires it.
        foreach (var target in Checks.NewTargets())
        {
            var project=await pass.SampleAsync([target.Build!.Project]);
            if (!project.Missing || project.Stamp?.Workspace!=target.Stamp!.Workspace) continue;
            var removal=new InputDrift(target.Stamp,VerificationLedger.RemovedProject,BuildRun:target.Run);
            if (Checks.Retire(removal))
                await EmitToolCallAsync(new ToolCallEvent(_request.SessionId,_request.TurnId,NewOperation()+":drift",
                    CheckResult.Server,"InputDrift",JsonSerializer.Serialize(removal),CommandExecutionStatus.Completed,
                    $"{target.Id}/{target.Scope} · {removal.Reason}，原构建不计通过"),settles:false);
        }
        foreach (var result in Checks.ToRecheck())
        {
            var sample = await pass.SampleAsync(result.Inputs);
            var current = sample.Stamp;
            var stamp = result.Stamp!;
            InputDrift change;
            if (stamp==current)
            {
                var path=result.Artifact?.Path ?? result.Build?.Artifact;
                var expected=result.Artifact?.Output ?? result.Build?.Output;
                if (path==null || expected==null || result.Run==null) continue;
                var output=await pass.SampleAsync([path]);
                if (output.Stamp==expected) continue;
                // Two checks may share the very same sources. Losing the binary
                // invalidates only its build, never the independent source check.
                change=new(stamp,output.Stamp==null ? "无法核对产物" : "产物变化或缺失",
                    Problem:output.Problem, BuildRun:result.Run);
            }
            else
            {
                var issue=current==null || stamp.Workspace!=current.Workspace || stamp.Scope!=current.Scope
                    ? "无法核对输入" : stamp.Content==current.Content ? "文档变化" : "输入变化";
                change=new(stamp,issue,current?.Content,sample.Problem);
            }
            if (change.Problem == InputProblem.Background && !_backgroundJobs.IsEmpty)
            {
                // Own jobs have a guaranteed post-exit checkpoint before delivery.
                // Other Turns may outlive us, so their interference must still
                // invalidate evidence if we cannot measure at our checkpoint.
                Checks.AwaitingBackground = true;
                RecheckAfterBatch = true;
                return;
            }
            var reason=change.Reason;
            if (!Checks.Invalidate(change)) continue;
            var detail = change.Problem == null ? "" : result.SamplingDetail(change.Problem);
            await EmitToolCallAsync(new ToolCallEvent(_request.SessionId,_request.TurnId,NewOperation()+":drift",
                CheckResult.Server,"InputDrift",JsonSerializer.Serialize(change),CommandExecutionStatus.Completed,
                $"{result.Id}/{result.Scope} · {reason}{detail} · 历史证据不代表当前版本"), settles:false);
        }
        Checks.AwaitingBackground = false;
        if (forCompletion) await Checks.RefreshPendingAsync(pass);
    }

    private async Task<string> RejectCommandAsync(string command, string reason, CheckDeclaration declaration = default)
    {
        Reports.NotStarted++;
        var invalid = declaration.Error;
        _toolOutcome = ToolOutcome.Failed;
        var id = OperationId;
        await _emit(new CommandExecutionEvent(_request.SessionId, _request.TurnId,
            id + ":cmd", command, CommandExecutionStatus.Failed, invalid ?? reason));
        if (invalid == null) await RecordCheckAsync(id, declaration.Evaluate(command, Checks.Version) is { } pending ? pending with { Execution = "未启动" } : null);
        return "Invalid command: " + (invalid ?? reason);
    }

    private static bool UnsafeCmdInput(string command) => OperatingSystem.IsWindows() &&
        (CommandEnvironment.PowerShellInCmd(command) || command.IndexOfAny(['\r', '\n']) >= 0 || command.TrimStart().StartsWith("@'", StringComparison.Ordinal) ||
         command.TrimStart().StartsWith("@\"", StringComparison.Ordinal));

    internal Func<System.Diagnostics.ProcessStartInfo, System.Diagnostics.Process?> StartProcess { get; init; } = System.Diagnostics.Process.Start;

    private async Task<string> ExecuteAsync(string command, int? timeoutMs, System.Diagnostics.ProcessStartInfo? direct, bool structured,
        CheckDeclaration declaration = default, Action<string>? completedOutput = null, CheckResult? producer = null)
    {
        if (declaration.Error is { } invalid) return await RejectCommandAsync(command, invalid);
        if (_request.Mode.Name == "coding" && _request.WorkMode is { AllowRunCommand: false })
            return await RejectCommandAsync(command, "Commands are unavailable in this work mode.", declaration);
        if (direct is null && UnsafeCmdInput(command))
            return await RejectCommandAsync(command, "cmd.exe requires a single line. Use RunScript for PowerShell syntax or RunProcess with arguments[].", declaration);
        var approvalId = Guid.NewGuid().ToString("N");
        var operation = OperationId;
        var itemId = operation + ":cmd";
        var outerOnly = direct is null || command.StartsWith("RunScript ", StringComparison.Ordinal) ||
            CommandEnvironment.IsShell(direct.FileName);
        Task Unverified(string stage="未启动") => RecordCheckAsync(operation, declaration.Evaluate(command, Checks.Version) is { } pending ? pending with { Execution = stage } : null);
        async Task<string> StaleArtifact()
        {
            RecheckAfterBatch=true;
            Reports.NotStarted++;
            _toolOutcome=ToolOutcome.Unverified;
            const string reason="Not executed: build inputs or artifact changed or unverified. Check checkPaths, rebuild the same target with build=true and artifact, then retry the original checkId/scope.";
            await _emit(new CommandExecutionEvent(_request.SessionId,_request.TurnId,itemId,command,CommandExecutionStatus.Unknown,reason));
            return reason;
        }
        // Don't request consent for known stale output. Consent can take time,
        // so it never replaces the pre-launch and post-execution observations.
        if (producer!=null && (producer.Run==null || !await CurrentBuildAsync(producer))) return await StaleArtifact();
        var ctx = new ApprovalContext(
            ApprovalKind.RunCommand,
            command,
            _request.Workspace,
            Command: direct is not null && command.StartsWith("RunProcess ", StringComparison.Ordinal)
                ? command + "\n" + string.Join(" ", direct.ArgumentList.Prepend(Path.GetFileNameWithoutExtension(direct.FileName)))
                : command);
        var (allowed, denial) = await ApproveAsync(ctx, approvalId);
        if (!allowed)
        {
            _toolOutcome = ToolOutcome.Declined;
            Reports.Declined++;
            await _emit(new CommandExecutionEvent(
                _request.SessionId, _request.TurnId, itemId, command, CommandExecutionStatus.Declined, denial ?? string.Empty));
            await Unverified("未获授权");
            return denial ?? "User declined the command.";
        }

        var start = direct ?? CreateShellStartInfo(command);
        var before = declaration == default ? null :
            await SampleAsync(declaration.Inputs, declaration.ResolveId(command), declaration.Scope);
        var artifact=declaration.Build?.Artifact;
        var originalOutput=artifact==null ? null :
            await new VerificationInputs(_request.Workspace,_cancellationToken).CaptureAsync([artifact]);
        var native=declaration.Native;
        if (native!=null && !await CurrentBuildAsync(native.Build))
            return await RejectCommandAsync(command,"Build changed during approval.",declaration);
        if (producer!=null && (before?.Stamp==null || !await CurrentBuildAsync(producer))) return await StaleArtifact();
        async Task<CheckResult> BindAsync(CheckResult raw)
        {
            var bound=raw.Bind(before,await SampleAsync(declaration.Inputs,raw.Id,raw.Scope));
            if (producer==null) return bound;
            if (!await CurrentBuildAsync(producer))
                return bound with { Complete=false,Passed=[],Stamp=null,Problem=InputProblem.Changed,InputIssue="检查期间输入变化" };
            return bound with { Artifact=new(producer.Run!,producer.Build!.Artifact!,producer.Build.Output!) };
        }
        System.Diagnostics.Process? launched;
        try { launched = StartProcess(start); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Reports.NotStarted++;
            _toolOutcome = ToolOutcome.Failed;
            await _emit(new CommandExecutionEvent(_request.SessionId, _request.TurnId, itemId, command,
                CommandExecutionStatus.Failed, "[启动失败] " + error.Message));
            await Unverified();
            return "Failed to start command: " + error.Message;
        }
        using var process = launched;
        if (process is null)
        {
            Reports.NotStarted++;
            _toolOutcome = ToolOutcome.Failed;
            await _emit(new CommandExecutionEvent(_request.SessionId, _request.TurnId, itemId, command,
                CommandExecutionStatus.Failed, "[启动失败]"));
            await Unverified();
            return "Failed to start command.";
        }

        HasProcess = true;
        HasShell |= outerOnly;
        RecheckAfterBatch |= Checks.HasCases;
        var lastEmitTick = _request.Clock.GetTimestamp();
        await _emit(new CommandExecutionEvent(
            _request.SessionId, _request.TurnId, itemId, command, CommandExecutionStatus.Running, string.Empty));

        var effectiveTimeoutMs = timeoutMs is int requested && requested > 0
            ? Math.Clamp(requested, 100, _limits.MaxCommandTimeoutMs)
            : _limits.CommandTimeoutMs;

        var bufferLock = new object();
        var lines = new System.Text.StringBuilder();
        var stdout = new System.Text.StringBuilder();
        var stderr = new System.Text.StringBuilder();
        int stdoutStart = 0, stderrStart = 0;
        // Pipe reads can end anywhere in a diagnostic. Merge complete lines in
        // arrival order and show partial lines without committing them to the log.
        void AppendLines(System.Text.StringBuilder stream, ReadOnlySpan<char> chunk, ref int start)
        {
            int end = chunk.LastIndexOf('\n');
            if (end < 0) return;
            int next = stream.Length - chunk.Length + end + 1;
            lines.Append(stream, start, next - start);
            start = next;
        }

        string Snapshot()
        {
            if (stdoutStart == stdout.Length && stderrStart == stderr.Length) return lines.ToString();
            var text = new System.Text.StringBuilder().Append(lines);
            text.Append(stdout, stdoutStart, stdout.Length - stdoutStart);
            // A display-only separator must not displace captured data at the limit.
            if (stdoutStart < stdout.Length && stderrStart < stderr.Length &&
                stdout.Length + stderr.Length < _limits.CommandOutputChars) text.Append('\n');
            text.Append(stderr, stderrStart, stderr.Length - stderrStart);
            return text.ToString();
        }

        var lastEmittedLen = 0;
        async Task<bool> PumpStreamAsync(StreamReader reader, System.Text.StringBuilder stream)
        {
            var pipe = new CommandOutput(reader);
            var chunk = new char[1024];
            try
            {
                while (true)
                {
                    var read = await pipe.ReadAsync(chunk).ConfigureAwait(false);
                    if (read == 0) return stream.Length <= _limits.CommandOutputChars;
                    string? toEmit = null;
                    lock (bufferLock)
                    {
                        // Keep one character past the limit to distinguish EOF at
                        // the boundary from additional data in a later read.
                        var remaining = _limits.CommandOutputChars - stream.Length;
                        if (remaining < 0) continue;
                        var count = read > remaining ? remaining + 1 : read;
                        stream.Append(chunk, 0, count);
                        if (stream == stdout) AppendLines(stdout, chunk.AsSpan(0, count), ref stdoutStart);
                        else AppendLines(stderr, chunk.AsSpan(0, count), ref stderrStart);

                        var now = _request.Clock.GetTimestamp();
                        var length = stdout.Length + stderr.Length;
                        if (length > lastEmittedLen && _request.Clock.GetElapsedTime(lastEmitTick,now).TotalMilliseconds >= 250)
                        {
                            lastEmitTick = now;
                            lastEmittedLen = length;
                            toEmit = Truncate(Snapshot(), _limits.CommandOutputChars);
                        }
                    }

                    if (toEmit is not null && !_cancellationToken.IsCancellationRequested)
                    {
                        try
                        {
                            await _emit(new CommandExecutionEvent(
                                _request.SessionId, _request.TurnId, itemId, command, CommandExecutionStatus.Running, toEmit)).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                        }
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        bool? assertionPassed = null;
        bool captureComplete = false;
        CheckResult? check = null;
        string? verification = null;
        string Report(int? exitCode, bool timedOut)
        {
            string json;
            lock (bufferLock)
                json = JsonSerializer.Serialize(new
                {
                    exitCode, timedOut, assertionPassed, verification, captureComplete, outerOnly,
                    manifest = check?.Manifest?.Report,
                    executionHint = outerOnly && !declaration.Desktop && completedOutput==null &&
                        (command.Contains('|') || declaration!=default || command.TrimStart().StartsWith("dotnet ",StringComparison.OrdinalIgnoreCase))
                        ? CommandEnvironment.OuterHint : null,
                    truncated = stdout.Length + stderr.Length > _limits.CommandOutputChars,
                    stdout = Truncate(stdout.ToString(), _limits.CommandOutputChars),
                    stderr = Truncate(stderr.ToString(), _limits.CommandOutputChars)
                });
            if (check==null) return json;
            var recovery=check.Execution switch
            {
                "超时" when declaration.Desktop => "No complete verdict. Split the scenario, pump UI callbacks with WaitUntil, bound each action and check completion before the next input. Do not block the UI thread.",
                "编译失败" => "The check did not launch. Check SDK/packages and the first error location: workspace project vs generated Program.cs. No behavior verdict.",
                "构建失败" => "Check the first diagnostic, actual build target and included sources; a failed build does not prove other files compiled.",
                "非零退出" when declaration.Desktop => "Check runner exited. Inspect stderr for the first exception; only explicit FAIL cases count as assertion failures.",
                _ => null
            };
            var fields = JsonSerializer.Serialize(new { native=check.Native, build=check.Build, buildRun=check.Build==null ? null : check.Run, stage = check.Execution ?? check.Manifest?.Issue, recovery,
                observed = check.Observed?.Length, accepted = Checks.Accepted(check), failures = check.Failed.Length });
            return json[..^1]+","+fields[1..];
        }
        async Task RecordInterruptedAsync()
        {
            string captured;
            lock (bufferLock) captured = stdout.ToString(0, Math.Min(stdout.Length, _limits.CommandOutputChars));
            // Terminating a process can manufacture EOF in the middle of an ID.
            captured = captured[..(captured.AsSpan().LastIndexOfAny('\r','\n') + 1)];
            check = declaration.Evaluate(command, Checks.Version, captured, complete: false);
            if (check == null) return;
            check = check with { Execution = _cancellationToken.IsCancellationRequested ? "取消" : "超时" };
            if (check.Failed.Length > 0 && !_cancellationToken.IsCancellationRequested)
                check = await BindAsync(check);
            verification = await RecordCheckAsync(operation, check);
        }

        var stdoutTask = PumpStreamAsync(process.StandardOutput, stdout);
        var stderrTask = PumpStreamAsync(process.StandardError, stderr);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);
        timeoutCts.CancelAfter(effectiveTimeoutMs);
        try
        {
            if (native!=null)
            {
                try { await native.ObserveAsync(process,timeoutCts.Token).ConfigureAwait(false); }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    TryKill(process);
                    native.Finish(true,process.HasExited);
                }
            }
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            if (native!=null) native.Finish(native.Result.Forced,true);
        }
        catch (OperationCanceledException) when (!_cancellationToken.IsCancellationRequested)
        {
            Reports.TimedOut++;
            _toolOutcome = ToolOutcome.Failed;
            var forced=!process.HasExited;
            TryKill(process);
            if (native!=null)
            {
                await WaitBrieflyAsync(process.WaitForExitAsync(),Task.CompletedTask);
                native.Finish(forced,process.HasExited);
            }
            await WaitBrieflyAsync(stdoutTask, stderrTask).ConfigureAwait(false);
            string snapshot;
            lock (bufferLock) snapshot = Snapshot();
            var timedOut = Truncate(snapshot, _limits.CommandOutputChars);
            var message = "Command timed out after " + effectiveTimeoutMs + "ms."
                + (timedOut.Length == 0 ? " [等待期间无输出]" : " [已收到输出]" + Environment.NewLine + timedOut);
            await _emit(new CommandExecutionEvent(
                _request.SessionId, _request.TurnId, itemId, command, CommandExecutionStatus.Failed, message));
            await RecordInterruptedAsync();
            return structured ? Report(null, true) : message;
        }
        catch (OperationCanceledException)
        {
            var forced=!process.HasExited;
            TryKill(process);
            if (native!=null)
            {
                await WaitBrieflyAsync(process.WaitForExitAsync(),Task.CompletedTask);
                native.Finish(forced,process.HasExited);
            }
            await WaitBrieflyAsync(stdoutTask, stderrTask).ConfigureAwait(false);
            await _emit(new CommandExecutionEvent(_request.SessionId, _request.TurnId, itemId, command,
                CommandExecutionStatus.Aborted, "[已取消]"));
            await RecordInterruptedAsync();
            throw;
        }

        await WaitBrieflyAsync(stdoutTask, stderrTask).ConfigureAwait(false);
        var stdoutComplete = stdoutTask.IsCompletedSuccessfully && stdoutTask.Result;
        var stderrComplete = stderrTask.IsCompletedSuccessfully && stderrTask.Result;
        string finalRaw, captured;
        lock (bufferLock)
        {
            finalRaw = Snapshot();
            captureComplete = stdoutComplete && stderrComplete && stdout.Length + stderr.Length <= _limits.CommandOutputChars;
            captured = stdout.ToString(0, Math.Min(stdout.Length, _limits.CommandOutputChars));
        }
        // Only EOF or a line terminator proves the last ID is whole. A nonzero
        // exit or stderr overflow alone does not invalidate a complete FAIL line.
        if (!stdoutComplete && declaration.Count != null)
            captured = captured[..(captured.AsSpan().LastIndexOfAny('\r','\n') + 1)];
        Reports.Exited(process.ExitCode);
        var output = Truncate(finalRaw, _limits.CommandOutputChars);
        check = declaration.Evaluate(command, Checks.Version, captured, process.ExitCode == 0 && captureComplete);
        if (check != null) check = (await BindAsync(check)) with
        {
            Execution = process.ExitCode != 0
                ? declaration.Desktop && !File.Exists(Path.Combine(start.Environment["JANUS_CHECK"]!,"run","JanusCheck.dll"))
                    ? "编译失败" : "非零退出"
                : !captureComplete ? "采集不完整" : null
        };
        if (check?.Build is { } target)
        {
            InputStamp? produced=null;
            if (artifact!=null && originalOutput!=null && process.ExitCode==0 && check.Stamp!=null &&
                await new VerificationInputs(_request.Workspace,_cancellationToken).CaptureAsync([artifact]) is { } after &&
                after.Workspace==originalOutput.Workspace && after!=originalOutput &&
                File.Exists(Path.Combine(_request.Workspace,artifact))) produced=after;
            check=check with { Build=target with { ExitCode=process.ExitCode,Output=produced },
                Execution=process.ExitCode==0 ? null : "构建失败",
                Complete=check.Stamp!=null, Failed=process.ExitCode==0 ? [] : ["build"],
                Passed=process.ExitCode==0 && check.Stamp!=null ? ["build"] : [] };
        }
        if (!string.IsNullOrEmpty(declaration.Expected) && check is { Complete: true })
        {
            assertionPassed = check.Passed.Length == 1;
            output += assertionPassed.Value ? "\n[stdout assertion passed]" : "\n[expected text not found in captured stdout]";
        }
        if (check != null)
        {
            verification = await RecordCheckAsync(operation, check);
            if (Checks.CorrectionBasis(check) is { } basis)
            {
                _pendingCorrection = (operation, check, basis);
                verification += $" · 仅当原点击坐标有误且本次已修正，可用 ConfirmCheckBaseline(runId={operation}, baseline={basis})，无需再次执行。";
            }
        }
        var status = process.ExitCode == 0 && assertionPassed != false ? CommandExecutionStatus.Completed : CommandExecutionStatus.Failed;
        if (status == CommandExecutionStatus.Failed) _toolOutcome = ToolOutcome.Failed;
        await _emit(new CommandExecutionEvent(
            _request.SessionId, _request.TurnId, itemId, command, status, $"[进程退出 {process.ExitCode}] " +
            (outerOnly ? "仅外层退出码，管道上游未核实 · " : "") + (!captureComplete ? "采集不完整 · " : "") +
            (verification ?? "未声明验证") + "\n" + output));
        if (process.ExitCode == 0 && captureComplete) completedOutput?.Invoke(captured);
        return structured ? Report(process.ExitCode, false) : output.Length == 0 ? status.ToString() : output;
    }

    private static async Task WaitBrieflyAsync(Task a, Task b)
    {
        try
        {
            await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private async Task<(bool Allowed, string? DenialMessage)> ApproveAsync(ApprovalContext ctx, string approvalId, bool explicitConsent = false)
    {
        var risk = explicitConsent || ApprovalRules.IsCatastrophic(ctx, out _);
        var source = !explicitConsent && _request.ApprovalPolicy == ApprovalPolicyKind.Bypass
            ? ApprovalOutcomeStatus.FullAccess
            : risk ? null : _approvals.Source(_request.SessionId, ctx.Kind);
        if (source is { } grant)
        {
            await _emit(new ApprovalEvaluatedEvent(_request.SessionId, _request.TurnId, approvalId + ":approval",
                approvalId, ctx.Kind, ctx.Kind.ToString(), grant));
            return (true, null);
        }

        var promptSummary = ctx.Summary;
        if (risk)
        {
            promptSummary = (explicitConsent ? "[仅本次] " : "[仅本次] 高风险操作 · ") + promptSummary;
        }
        else if (_request.ApprovalPolicy == ApprovalPolicyKind.Auto)
        {
            var evaluation = ApprovalRules.EvaluateAuto(ctx);
            if (evaluation.Verdict == ApprovalVerdictKind.Allow)
            {
                await _emit(new ApprovalEvaluatedEvent(
                    _request.SessionId,
                    _request.TurnId,
                    approvalId + ":approval",
                    approvalId,
                    ctx.Kind,
                    $"{ctx.Summary} ({evaluation.Reason})",
                    ApprovalOutcomeStatus.AutoApproved));
                return (true, null);
            }

            promptSummary = $"{ctx.Summary}\n[自动审批] {evaluation.Reason}";
        }
        else if (_request.ApprovalPolicy == ApprovalPolicyKind.Assist && ctx.Kind != ApprovalKind.RunHook)
        {
            if (_judge is null)
            {
                promptSummary = $"{ctx.Summary}\n[辅助审批] No auxiliary approval model configured.";
            }
            else
            {
                var evaluation = await _judge.EvaluateAsync(ctx, _cancellationToken);
                if (evaluation.Verdict == ApprovalVerdictKind.Allow)
                {
                    await _emit(new ApprovalEvaluatedEvent(
                        _request.SessionId,
                        _request.TurnId,
                        approvalId + ":approval",
                        approvalId,
                        ctx.Kind,
                        $"{ctx.Summary} ({evaluation.Reason})",
                        ApprovalOutcomeStatus.AssistApproved));
                    return (true, null);
                }

                if (evaluation.Verdict == ApprovalVerdictKind.Deny)
                {
                    await _emit(new ApprovalEvaluatedEvent(
                        _request.SessionId,
                        _request.TurnId,
                        approvalId + ":approval",
                        approvalId,
                        ctx.Kind,
                        $"{ctx.Summary} ({evaluation.Reason})",
                        ApprovalOutcomeStatus.Declined));
                    return (false, "Approval judge declined: " + evaluation.Reason);
                }

                promptSummary = $"{ctx.Summary}\n[辅助审批] {evaluation.Reason}";
            }
        }

        ApprovalDecision decision;
        using (Timer.Approval())
        {
            var wait = _approvals.WaitAsync(_request.SessionId, ctx.Kind, approvalId, _cancellationToken, risk, requirePrompt: true);
            await _emit(new ApprovalRequestedEvent(
                _request.SessionId, _request.TurnId, approvalId, approvalId, ctx.Kind, promptSummary, risk));
            decision = await wait;
        }
        await _emit(new ApprovalResolvedEvent(_request.SessionId, _request.TurnId, approvalId, decision));
        return (decision != ApprovalDecision.Decline, null);
    }

    internal static IReadOnlyList<PlanStepState> ParsePlanSteps(string steps,HashSet<int>? implicitIds=null,HashSet<int>? implicitStates=null)
    {
        var parsed = new List<PlanStepState>();
        if (string.IsNullOrWhiteSpace(steps))
        {
            return parsed;
        }

        var hasNewlines = steps.IndexOfAny(['\r', '\n']) >= 0;
        var separators = hasNewlines || TryStripMarkdownChecklist(steps, out _, out _) || steps.Contains('\t') ? new[] { '\r', '\n' } : new[] { '\r', '\n', ';' };
        foreach (var raw in steps.Split(separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var line = raw;
            PlanStepStatus? checkboxStatus = null;
            if (TryStripMarkdownChecklist(line, out var strippedLabel, out var parsedCheckboxStatus))
            {
                line = strippedLabel;
                checkboxStatus = parsedCheckboxStatus;
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                line = line[2..].Trim();
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (checkboxStatus is not null)
            {
                implicitIds?.Add(parsed.Count);
                parsed.Add(new PlanStepState("s" + (parsed.Count + 1), line, checkboxStatus.Value));
                continue;
            }

            var pipeOrTab = line.Split(['|', '\t'], 3, StringSplitOptions.TrimEntries);
            if (pipeOrTab.Length == 3)
            {
                parsed.Add(new PlanStepState(pipeOrTab[0], pipeOrTab[1], NormalizeStepStatus(pipeOrTab[2]) ?? PlanStepStatus.Pending));
                continue;
            }

            if (pipeOrTab.Length == 2)
            {
                var status = NormalizeStepStatus(pipeOrTab[0]);
                if (status is not null)
                {
                    implicitIds?.Add(parsed.Count);
                    parsed.Add(new PlanStepState("s" + (parsed.Count + 1), pipeOrTab[1], status.Value));
                }
                else
                {
                    implicitStates?.Add(parsed.Count);
                    parsed.Add(new PlanStepState(pipeOrTab[0], pipeOrTab[1], PlanStepStatus.Pending));
                }

                continue;
            }

            var colonIdx = line.IndexOf(':');
            if (colonIdx > 0 && colonIdx < line.Length - 1)
            {
                var head = line[..colonIdx].Trim();
                var tail = line[(colonIdx + 1)..].Trim();
                var status = NormalizeStepStatus(head);
                if (status is not null)
                {
                    implicitIds?.Add(parsed.Count);
                    parsed.Add(new PlanStepState("s" + (parsed.Count + 1), tail, status.Value));
                    continue;
                }

                if (IsCompactStepId(head))
                {
                    var secondColon = tail.LastIndexOf(':');
                    if (secondColon > 0 && secondColon < tail.Length - 1)
                    {
                        var maybeStatus = NormalizeStepStatus(tail[(secondColon + 1)..].Trim());
                        if (maybeStatus is not null)
                        {
                            parsed.Add(new PlanStepState(head, tail[..secondColon].Trim(), maybeStatus.Value));
                            continue;
                        }
                    }

                    implicitStates?.Add(parsed.Count);
                    parsed.Add(new PlanStepState(head, tail, PlanStepStatus.Pending));
                    continue;
                }
            }

            implicitIds?.Add(parsed.Count);
            implicitStates?.Add(parsed.Count);
            parsed.Add(new PlanStepState("s" + (parsed.Count + 1), line, PlanStepStatus.Pending));
        }

        return parsed;
    }

    private static bool TryStripMarkdownChecklist(string raw, out string label, out PlanStepStatus status)
    {
        var s = raw.AsSpan().TrimStart();
        if (s.StartsWith("- ") || s.StartsWith("* ") || s.StartsWith("+ "))
        {
            s = s[2..].TrimStart();
        }
        else
        {
            var digits = 0;
            while (digits < s.Length && char.IsAsciiDigit(s[digits])) digits++;
            if (digits > 0 && digits + 1 < s.Length && (s[digits] == '.' || s[digits] == ')') && s[digits + 1] == ' ')
            {
                s = s[(digits + 2)..].TrimStart();
            }
        }

        if (s.Length >= 3 && s[0] == '[' && s[2] == ']')
        {
            var marker = s[1];
            PlanStepStatus? mapped = marker switch
            {
                'x' or 'X' or '✓' or '✔' => PlanStepStatus.Completed,
                '~' or '>' or '/' or '-' => PlanStepStatus.InProgress,
                '!' => PlanStepStatus.Blocked,
                ' ' => PlanStepStatus.Pending,
                _ => null
            };
            if (mapped is not null)
            {
                status = mapped.Value;
                label = s[3..].Trim().ToString();
                return true;
            }
        }

        label = raw;
        status = PlanStepStatus.Pending;
        return false;
    }

    private static bool IsCompactStepId(string token)
    {
        if (token.Length is 0 or > 24) return false;
        foreach (var ch in token)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static PlanStepStatus? NormalizeStepStatus(string value) => value.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant() switch
    {
        "pending" => PlanStepStatus.Pending,
        "inprogress" => PlanStepStatus.InProgress,
        "completed" => PlanStepStatus.Completed,
        "complete" => PlanStepStatus.Completed,
        "blocked" => PlanStepStatus.Blocked,
        "failed" => PlanStepStatus.Failed,
        _ => null
    };

    private static string Truncate(string text, int limit)
    {
        if (text.Length <= limit)
        {
            return text;
        }

        return text[..limit] + "\n(truncated)";
    }

    private static async Task<string> ReadCompletedAsync(Task<string> task)
    {
        try
        {
            return await task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static void TryKill(System.Diagnostics.Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }
}
