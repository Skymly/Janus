using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;
using Janus.Protocols.Acp;
using Janus.Protocols.Worker;
using Janus.Runtime;

namespace Janus.Worker;

internal static class Program
{
    [DllImport("libc")]
    private static extern int setpgid(int pid, int pgid);
    [DllImport("libc")]
    private static extern int kill(int pid, int signal);

    public static async Task<int> Main()
    {
        if (!OperatingSystem.IsWindows() && setpgid(0, 0) != 0) return 2;
        var pipe = new WorkerPipe(Console.OpenStandardInput(), Console.OpenStandardOutput());
        Console.SetOut(TextWriter.Null);
        try
        {
            await pipe.SendAsync(Guid.Empty, 0, "Ready", Environment.ProcessId);
            Task? running = null;
            Turn? turn = null;
            while (true)
            {
                var frame = await pipe.ReadAsync();
                if (frame.Method == "StartTurn")
                {
                    if (turn != null && (turn.Worker != frame.WorkerId || frame.Epoch <= turn.Epoch)) return 2;
                    if (running != null) await running;
                    turn = new Turn(pipe, frame.WorkerId, frame.Epoch);
                    var next = turn;
                    running = Task.Run(() => next.RunAsync(frame.Read<Launch>()));
                    _ = running.ContinueWith(_ => Environment.Exit(3), TaskContinuationOptions.OnlyOnFaulted);
                    continue;
                }
                if (turn == null || frame.WorkerId != turn.Worker || frame.Epoch != turn.Epoch) continue;
                if (frame.Method == "Shutdown") return 0;
                await turn.ReceiveAsync(frame);
            }
        }
        catch (EndOfStreamException) { return 0; }
        catch (Exception) { return 2; }
        finally
        {
            if (!OperatingSystem.IsWindows()) kill(-Environment.ProcessId, 9);
        }
    }
}

internal sealed class Turn(WorkerPipe pipe, Guid worker, long epoch)
{
    internal Guid Worker => worker;
    internal long Epoch => epoch;
    private readonly ApprovalGate _approvals = new();
    private readonly SteerMailbox _mailbox = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly ConcurrentDictionary<long, Channel<Microsoft.Extensions.AI.ChatResponseUpdate>> _streams = new();
    private long _id;
    internal CancellationToken Stop => _stop.Token;

    internal async Task ReceiveAsync(Frame frame)
    {
        switch (frame.Method)
        {
            case "Probe": await BeatAsync(); break;
            case "Cancel": await _stop.CancelAsync(); break;
            case "Steer":
                var steer = frame.Read<Steer>();
                _mailbox.TryPost(steer.Id, steer.Text);
                break;
            case "Decision":
                var decision = frame.Read<Decision>();
                _approvals.TryResolve(decision.Id, decision.Value);
                break;
            case "Update":
                if (_streams.TryGetValue(frame.Id, out var stream) && !stream.Writer.TryWrite(frame.Read<Microsoft.Extensions.AI.ChatResponseUpdate>()))
                    stream.Writer.TryComplete(new IOException("Model stream overflow."));
                break;
            case "ModelFailure":
                if (_streams.ContainsKey(frame.Id) && _pending.TryGetValue(frame.Id, out var failed))
                    failed.TrySetException(frame.Read<ModelFailure>() switch
                    {
                        { Kind: ModelFailureKind.KiloRejection, Status: 401 or 403 } failure =>
                            new KiloRejectionException(failure.Status.Value),
                        { Kind: ModelFailureKind.Http, Status: int status } =>
                            new HttpRequestException("Model request failed.", null, (System.Net.HttpStatusCode)status),
                        { Kind: ModelFailureKind.Timeout } => new TimeoutException(),
                        { Kind: ModelFailureKind.Transport } => new IOException("Model transport interrupted."),
                        { Kind: ModelFailureKind.Incomplete } => new IncompleteResponseException("上游响应不完整"),
                        _ => new InvalidOperationException("Model request failed.")
                    });
                break;
            case "Ack":
            case "Denied":
                if (_pending.TryGetValue(frame.Id, out var pending))
                {
                    if (frame.Method == "Ack") pending.TrySetResult(frame.Data);
                    else pending.TrySetException(new InvalidOperationException("Gateway capability unavailable."));
                }
                break;
        }
    }

    internal async Task<T> CallAsync<T>(string method, object args, CancellationToken token = default,
        Channel<Microsoft.Extensions.AI.ChatResponseUpdate>? stream = null)
    {
        var id = Interlocked.Increment(ref _id);
        var reply = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = reply;
        if (stream != null) _streams[id] = stream;
        try
        {
            if (args is RuntimeEvent ev) await pipe.SendAsync(worker, epoch, method, ev, id, token);
            else await pipe.SendAsync(worker, epoch, method, args, id, token);
            var data = await reply.Task.WaitAsync(token);
            return data.Deserialize<T>(WorkerPipe.Json)!;
        }
        finally
        {
            _pending.TryRemove(id, out _);
            _streams.TryRemove(id, out _);
            stream?.Writer.TryComplete();
        }
    }

    internal T Call<T>(string method, object args) => CallAsync<T>(method, args, Stop).GetAwaiter().GetResult();

    private Task BeatAsync()
    {
        using var current = Process.GetCurrentProcess();
        return pipe.SendAsync(worker, epoch, "Heartbeat",
            new Sample(current.Id, current.PrivateMemorySize64, (long)current.TotalProcessorTime.TotalMilliseconds));
    }

    private async Task HeartbeatsAsync(CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await BeatAsync();
                await Task.Delay(1000, stop);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task<VerificationLedger?> RestoreChecksAsync(int count)
    {
        if (count == 0) return null;
        var ledger = new VerificationLedger();
        // Page separately from the prompt so long-running goals do not inflate the launch frame.
        for (var offset = 0; offset < count;)
        {
            var steps = await CallAsync<VerificationStep[]>("InitialChecks", offset, Stop);
            if (steps.Length == 0 || steps.Length > count - offset) throw new InvalidDataException();
            foreach (var step in steps)
                if (!ledger.Restore(step)) throw new InvalidDataException();
            offset += steps.Length;
        }
        return ledger;
    }

    internal async Task RunAsync(Launch launch)
    {
        var start = launch.Start;
        if (start.Identity.Epoch != epoch || start.Version != 1) throw new InvalidDataException();
        using var heart = new CancellationTokenSource();
        var heartbeat = HeartbeatsAsync(heart.Token);
        using var trace = new Activity("Worker.Turn");
        if (launch.TraceParent != null) trace.SetParentId(launch.TraceParent);
        trace.Start();
        var session = start.Identity.SessionId;
        var turn = start.Identity.TurnId;
        RuntimeEvent terminal = new TurnFailedEvent(session, turn, "Worker ended without a terminal event.");
        try
        {
            var remote = new RemoteCapabilities(this, launch.ChildLimit);
            WorkspaceCoordinator.Current = remote;
            _approvals.CurrentGrant = kind => Call<ApprovalOutcomeStatus?>("GrantSource", kind);
            var request = new TurnRequest(session, turn, start.Workspace.LocalRoot, start.UserText, Modes.Resolve(start.Mode),
                launch.History, start.ForceCompact, launch.Servers.Select((name, handle) => new RemoteMcp(this, name, handle)).ToArray(),
                launch.Model == null ? null : new ModelSettings("", launch.Model, null, launch.Provider),
                start.WorkMode, start.ApprovalPolicy, ModelOptions: launch.Options, ModelCapabilities: launch.Capabilities)
            {
                HostManagesMcp = true, ContextRetention = launch.Retention, Rules = start.Rules,
                Customizations = new(launch.Index ?? "", launch.Index == null ? null : remote)
                {
                    RequestedSkill = launch.Skill,
                    Hooks = launch.Hooks.Select((h, i) => new TurnHook(h.Id, h.Name, h.Stage, h.Tool, h.Timeout, h.Output,
                        () => Call<bool>("HookTrusted", i), _ => null, _ => false, h.HighRisk)
                    {
                        InvokeRemote = (input, timeout, output, ct) => CallAsync<HookResult>("Hook", new HookCall(i, input, timeout, output), ct)
                    }).ToImmutableArray()
                },
                ImagePrompt = launch.Images == null ? null : new ImagePrompt(launch.Images), ImageInputVariant = launch.Variant,
                Vision = launch.Vision == null ? null : new VisionRoute(launch.Vision, () => new RemoteModel(this, "vision"),
                    MaxOutputTokens: launch.VisionMaxOutputTokens),
                VisionMode = launch.VisionMode,
                CreateApprovalClient = launch.CanJudge ? () => new RemoteModel(this, "approval") : null,
                CreateCompactionClient = launch.CanCompact ? () => new RemoteModel(this, "compact") : null,
                SaveFrame = bytes => Call<string?>("Frame", bytes),
                Diagnostics = area => Call<DiagnosticSnapshot>("Diagnostics", area),
                AuditWorkspace = launch.CanAudit ? (edits, ct) => CallAsync<WorkspaceAudit>("Audit", edits, ct).GetAwaiter().GetResult() : null,
                InitialTasks = launch.Tasks, InitialTaskTitle = launch.TaskTitle, RetiredTasks = launch.Retired,
                InitialChecks = await RestoreChecksAsync(launch.CheckCount),
                Subagents = launch.ChildLimit == 0 ? null : remote, SubagentDepth = start.SubagentDepth, AllowedWritePaths = start.AllowedWritePaths
            };
            ITurnEngine engine = launch.Scripted || start.Mode == "external"
                ? HostEngines.Create(launch.Scripted) : launch.Model == null
                    ? new ModelTurnEngine(null) : new CodingLiteTurnEngine(new RemoteModel(this, "main"))
                        { RemoteResponses = launch.UsesResponses };
            await using var disposable = engine as IAsyncDisposable;
            await foreach (var ev in engine.RunAsync(request, _approvals, _mailbox, Stop))
            {
                if (ev is ApprovalRequestedEvent action)
                    _ = _approvals.WaitAsync(session, action.Kind, action.ApprovalId, Stop, action.SingleUse, true);
                await SendConsumedAsync();
                if (ev is TurnCompletedEvent or TurnAbortedEvent or TurnFailedEvent) { terminal = ev; break; }
                await CallAsync<bool>("RuntimeEvent", ev);
            }
        }
        catch (OperationCanceledException) when (Stop.IsCancellationRequested) { terminal = new TurnAbortedEvent(session, turn); }
        catch (Exception) { terminal = new TurnFailedEvent(session, turn, "Worker execution failed."); }
        finally
        {
            heart.Cancel();
            await heartbeat;
            _approvals.CancelAll();
            WorkspaceCoordinator.Current = WorkspaceCoordinator.Local;
        }
        await SendConsumedAsync();
        await pipe.SendAsync(worker, epoch, "RuntimeEvent", terminal);
    }

    private Task SendConsumedAsync() => _mailbox.TakeConsumed() is { Length: > 0 } consumed
        ? pipe.SendAsync(worker, epoch, "SteerConsumed", consumed) : Task.CompletedTask;
}
