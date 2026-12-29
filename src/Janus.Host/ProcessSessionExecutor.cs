using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Janus.Protocols.Worker;
using Janus.Runtime;

namespace Janus.Host;

internal sealed class ProcessSessionExecutor : ISessionExecutor
{
    private readonly WorkerSlot _slot;
    private readonly Func<ExecutionIdentity, RuntimeEvent, Task> _publish;
    private readonly CancellationTokenSource _cancel = new();
    private readonly CancellationTokenSource _finished = new();
    private readonly Channel<Steer> _commands = Channel.CreateBounded<Steer>(128);
    private readonly ConcurrentQueue<string> _consumed = new();
    internal CompositeTurnEngine Engine { get; }
    private readonly string? _trace = Activity.Current?.Id;
    private long _lastBeat;
    public SessionStart Start { get; }
    public TurnRequest Request { get; }
    public ExecutionCapabilities Capabilities { get; }
    public ApprovalGate Approvals { get; }
    public Task Completion { get; }
    public bool IsCancellationRequested => _cancel.IsCancellationRequested;
    public void Cancel() => _ = _cancel.CancelAsync();
    public bool TryPostSteer(string id, string text) => !IsCancellationRequested && _commands.Writer.TryWrite(new(id, text));
    public string[] TakeConsumedSteers()
    {
        var ids = new List<string>();
        while (_consumed.TryDequeue(out var id)) ids.Add(id);
        return ids.ToArray();
    }

    internal ProcessSessionExecutor(WorkerSlot slot, CompositeTurnEngine engine, SessionStart start, TurnRequest request,
        ApprovalGate approvals, Func<ExecutionIdentity, RuntimeEvent, Task> publish)
    {
        _slot = slot;
        Engine = engine;
        Start = start;
        Request = request;
        Capabilities = new(start, request, approvals);
        Approvals = approvals;
        _publish = publish;
        Completion = Task.Run(RunAsync);
    }

    private Launch Payload() => new(Start, Engine.IsScripted, _trace, Request.Prior.ToArray(), Request.ContextRetention,
        TurnInstructions.Label(Request.Model?.Model, Request.Model?.ApiKey),
        TurnInstructions.Label(Request.Model?.ProviderId, Request.Model?.ApiKey), Request.ModelOptions, Request.ModelCapabilities,
        Request.ImageInputVariant, Request.ImagePrompt?.Parts.ToArray(), Request.Vision?.Target,
        Request.CreateCompactionClient != null, Request.CreateApprovalClient != null, Request.AuditWorkspace != null,
        Request.Extra.Select(c => c.ServerName).ToArray(),
        Request.Customizations.Access == null ? null : Request.Customizations.IndexText, Request.Customizations.RequestedSkill,
        Request.Subagents?.MaxConcurrency ?? 0, Request.InitialTasks?.ToArray(), Request.InitialTaskTitle, Request.RetiredTasks?.ToArray(),
        Request.Customizations.Hooks.Select(h => new HookDescriptor(h.DefinitionId, h.Name, h.Stage, h.Tool,
            h.TimeoutMs, h.OutputChars, h.HighRisk)).ToArray(), Request.InitialChecks?.History.Count ?? 0,
        ChatClientFactory.UsesResponses(Request.Model, Request.ModelOptions, Request.ModelCapabilities),
        Request.VisionMode, Request.Vision?.MaxOutputTokens ?? 16);

    private async Task RunAsync()
    {
        IDisposable permit;
        try { permit = await _slot.Budget.EnterAsync(Start.SubagentDepth, _cancel.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            await _publish(Start.Identity, new TurnAbortedEvent(Request.SessionId, Request.TurnId)).ConfigureAwait(false);
            return;
        }
        using var admission = permit;
        await _slot.Ownership.WaitAsync().ConfigureAwait(false);
        RuntimeEvent terminal;
        try
        {
            await _slot.Budget.StartAsync(_slot, Start, _cancel.Token).ConfigureAwait(false);
            var pipe = _slot.Pipe!;
            var worker = _slot.Status!.WorkerId;
            var epoch = Start.Identity.Epoch;
            _lastBeat = Environment.TickCount64;
            var watch = WatchAsync(_slot.Child!, pipe, worker, epoch, _finished.Token);
            using var calls = new WorkerCapabilities(this, pipe, worker, _cancel.Token);
            try
            {
                await pipe.SendAsync(worker, epoch, "StartTurn", Payload()).ConfigureAwait(false);
                _ = ControlsAsync(pipe, worker, epoch, _finished.Token);
                try { terminal = await ReceiveAsync(pipe, worker, epoch, calls).ConfigureAwait(false); }
                catch
                {
                    // A dead Worker may have left a background writer. Close
                    // its job before releasing reservations owned by calls.
                    _finished.Cancel();
                    await watch.ConfigureAwait(false);
                    await _slot.EndAsync(IsCancellationRequested ? "cancel-timeout" : "worker-exited").ConfigureAwait(false);
                    throw;
                }
            }
            finally
            {
                _finished.Cancel();
                await watch.ConfigureAwait(false);
            }
            if (Start.SubagentDepth > 0 || IsCancellationRequested || !_slot.TryWarm())
                await _slot.EndAsync(null).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (IsCancellationRequested)
        {
            await _slot.EndAsync(null).ConfigureAwait(false);
            terminal = new TurnAbortedEvent(Request.SessionId, Request.TurnId);
        }
        catch (Exception ex)
        {
            var reason = IsCancellationRequested ? "cancel-timeout" :
                ex is EndOfStreamException ? "worker-exited" : ex is InvalidDataException ? "protocol-error" : "worker-failed";
            if (_slot.Status?.State != "Faulted") await _slot.EndAsync(reason).ConfigureAwait(false);
            terminal = new TurnFailedEvent(Request.SessionId, Request.TurnId, "Worker stopped: " + reason);
        }
        finally
        {
            _commands.Writer.TryComplete();
            _slot.Ownership.Release();
        }
        await _publish(Start.Identity, terminal).ConfigureAwait(false);
        Approvals.CancelAll();
    }

    private async Task<RuntimeEvent> ReceiveAsync(WorkerPipe pipe, Guid worker, long epoch, WorkerCapabilities calls)
    {
        while (true)
        {
            var frame = await pipe.ReadAsync().ConfigureAwait(false);
            if (frame.WorkerId != worker || frame.Epoch != epoch) continue;
            var now = DateTimeOffset.UtcNow;
            if (frame.Method == "Heartbeat")
            {
                var sample = frame.Read<Sample>();
                if (sample.Pid != _slot.Status!.Pid) throw new InvalidDataException();
                Interlocked.Exchange(ref _lastBeat, Environment.TickCount64);
                _slot.Status = _slot.Status with { PrivateBytes = sample.PrivateBytes, CpuMs = sample.CpuMs, Heartbeat = now, SampledAt = now };
                continue;
            }
            if (frame.Method == "SteerConsumed")
            {
                foreach (var id in frame.Read<string[]>()) _consumed.Enqueue(id);
                continue;
            }
            if (frame.Method != "RuntimeEvent")
            {
                calls.Dispatch(frame);
                continue;
            }
            var ev = frame.Read<RuntimeEvent>();
            if (ev.SessionId != Request.SessionId || ev.TurnId != Request.TurnId) throw new InvalidDataException();
            _slot.Status = _slot.Status! with { LastPhase = ev.GetType().Name, SampledAt = now,
                State = ev is ApprovalRequestedEvent ? "WaitingApproval" : "Running" };
            if (ev is TurnCompletedEvent or TurnAbortedEvent or TurnFailedEvent) return ev;
            await _publish(Start.Identity, ev).ConfigureAwait(false);
            if (ev is ApprovalRequestedEvent approval)
                _ = ForwardDecisionAsync(pipe, worker, epoch, approval);
            await pipe.SendAsync(worker, epoch, "Ack", true, frame.Id).ConfigureAwait(false);
        }
    }

    private async Task ForwardDecisionAsync(WorkerPipe pipe, Guid worker, long epoch, ApprovalRequestedEvent approval)
    {
        try
        {
            var answer = await Approvals.WaitAsync(Request.SessionId, approval.Kind, approval.ApprovalId,
                _cancel.Token, approval.SingleUse, true).ConfigureAwait(false);
            await pipe.SendAsync(worker, epoch, "Decision", new Decision(approval.ApprovalId, answer),
                token: _finished.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    private async Task ControlsAsync(WorkerPipe pipe, Guid worker, long epoch, CancellationToken done)
    {
        try
        {
            await foreach (var steer in _commands.Reader.ReadAllAsync(done))
                await pipe.SendAsync(worker, epoch, "Steer", steer, token: done).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    private async Task WatchAsync(Process child, WorkerPipe pipe, Guid worker, long epoch, CancellationToken done)
    {
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(done, _cancel.Token);
            while (!stop.IsCancellationRequested)
            {
                try { await Task.Delay(1000, stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                var silence = Environment.TickCount64 - Interlocked.Read(ref _lastBeat);
                if (silence < 6000) continue;
                if (child.HasExited || silence >= 12000) break;
                _ = pipe.SendAsync(worker, epoch, "Probe", true, token: done);
            }
            if (done.IsCancellationRequested || child.HasExited) return;
            _ = pipe.SendAsync(worker, epoch, "Cancel", true, token: done);
            await Task.Delay(2000, done).ConfigureAwait(false);
            _ = pipe.SendAsync(worker, epoch, "Shutdown", true, token: done);
            await Task.Delay(1000, done).ConfigureAwait(false);
            if (!child.HasExited) child.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException) { }
    }

    public async ValueTask DisposeAsync()
    {
        Cancel();
        await Completion.ConfigureAwait(false);
    }
}
