using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Janus.Protocols.Worker;
using Janus.Runtime;

namespace Janus.Host;

public sealed record WorkerObservation(string SessionId, Guid WorkerId, long Epoch, int Pid, string State,
    DateTimeOffset StartedAt, DateTimeOffset? Heartbeat, long PrivateBytes, long StartupMs,
    string LastPhase, int? ExitCode, string? Reason, DateTimeOffset SampledAt, long CpuMs = 0);

internal sealed class WorkerSupervisor(CompositeTurnEngine engine) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, WorkerSlot> _slots = new();
    private readonly WorkerBudget _budget = new();

    internal WorkerObservation[] Snapshot() => _slots.Values.Select(s => s.Status).OfType<WorkerObservation>().ToArray();

    internal Task<bool>? Restart(string id, long expected, long epoch, string mode)
    {
        if (!_slots.TryGetValue(id, out var slot) || !slot.Ownership.Wait(0)) return null;
        if (slot.Status is not { State: "Faulted" } status || status.Epoch != expected)
        {
            slot.Ownership.Release();
            return null;
        }
        return Task.Run(async () =>
        {
            try
            {
                // Handshake only: no replay, model request, approval or tool dispatch.
                await slot.StartAsync(new ExecutionIdentity(id, "", epoch), mode).ConfigureAwait(false);
                if (slot.TryWarm()) return true;
                await slot.EndAsync(null).ConfigureAwait(false);
                return false;
            }
            catch
            {
                await slot.EndAsync("restart-failed").ConfigureAwait(false);
                return false;
            }
            finally { slot.Ownership.Release(); }
        });
    }

    internal ISessionExecutor Dispatch(SessionStart start, TurnRequest request, ApprovalGate approvals,
        Func<ExecutionIdentity, RuntimeEvent, Task> publish) =>
        new ProcessSessionExecutor(_slots.GetOrAdd(request.SessionId, _ => new WorkerSlot(_budget, engine.WorkerExecutable)), engine,
            start, request, approvals, publish);

    public async ValueTask DisposeAsync() =>
        await Task.WhenAll(_slots.Values.Select(s => s.StopAsync())).ConfigureAwait(false);
}

// One slot serializes warm handoff, idle reaping and shutdown. It never takes
// the Host gate while holding a lock needed by a control message.
internal sealed class WorkerSlot(WorkerBudget budget, string executable)
{
    internal WorkerBudget Budget => budget;
    private IDisposable? _tree;
    private bool _warm;
    internal volatile WorkerObservation? Status;
    internal readonly SemaphoreSlim Ownership = new(1);
    internal Process? Child;
    internal WorkerPipe? Pipe;
    private CancellationTokenSource? _idle;

    internal async Task StartAsync(ExecutionIdentity identity, string mode)
    {
        _idle?.Cancel();
        _idle?.Dispose();
        _idle = null;
        ReleaseWarm();
        if (Child is { HasExited: false })
        {
            Status = Status! with { Epoch = identity.Epoch, State = "Running", LastPhase = "StartTurn" };
            return;
        }
        Child?.Dispose();
        Child = null;
        _tree?.Dispose();
        _tree = null;
        var path = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? executable + ".exe" : executable);
        var launch = new ProcessStartInfo(path)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory
        };
        launch.Environment.Clear();
        foreach (var key in new[] { "SystemRoot", "WINDIR", "ComSpec", "PATH", "PATHEXT", "TEMP", "TMP", "TMPDIR",
            "USERPROFILE", "HOME", "DOTNET_ROOT", "DOTNET_PROCESSOR_COUNT", "LANG", "LOCALAPPDATA" })
            if (Environment.GetEnvironmentVariable(key) is { } value) launch.Environment[key] = value;
        if (mode == "external")
            foreach (var key in new[] { "JANUS_ACP_CLIENT_COMMAND", "JANUS_ACP_CLIENT_ARGS" })
                if (Environment.GetEnvironmentVariable(key) is { } value) launch.Environment[key] = value;
        var now = DateTimeOffset.UtcNow;
        Status = new(identity.SessionId, Guid.NewGuid(), identity.Epoch, 0, "Starting", now,
            null, 0, 0, "Spawn", null, null, now);
        Child = Process.Start(launch) ?? throw new IOException();
        var tree = _tree = WorkerTree.Track(Child);
        // Descendants may inherit a pipe, so EOF cannot be the prerequisite
        // for closing the job after its leader has already exited.
        Child.Exited += (_, _) => tree.Dispose();
        Child.EnableRaisingEvents = true;
        _ = Child.StandardError.BaseStream.CopyToAsync(Stream.Null);
        Status = Status with { Pid = Child.Id };
        Pipe = new WorkerPipe(Child.StandardOutput.BaseStream, Child.StandardInput.BaseStream);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ready = await Pipe.ReadAsync(timeout.Token).ConfigureAwait(false);
        if (ready.Method != "Ready" || ready.Read<int>() != Child.Id) throw new InvalidDataException();
        Status = Status with { State = "Running", LastPhase = "Ready", StartupMs = (long)(DateTimeOffset.UtcNow - now).TotalMilliseconds };
    }

    internal bool TryWarm()
    {
        if (!budget.Warm.Wait(0)) return false;
        _warm = true;
        Status = Status! with { State = "Warm", SampledAt = DateTimeOffset.UtcNow };
        _idle = new();
        _ = ReapAsync(Child!, _idle.Token);
        return true;
    }

    private void ReleaseWarm()
    {
        if (!_warm) return;
        _warm = false;
        budget.Warm.Release();
    }

    private async Task ReapAsync(Process child, CancellationToken token)
    {
        try
        {
            await Task.WhenAny(child.WaitForExitAsync(token), Task.Delay(TimeSpan.FromSeconds(60), token)).ConfigureAwait(false);
            await Ownership.WaitAsync(token).ConfigureAwait(false);
            try { if (!token.IsCancellationRequested) await EndAsync(child.HasExited ? "worker-exited" : null).ConfigureAwait(false); }
            finally { Ownership.Release(); }
        }
        catch (OperationCanceledException) { }
    }

    internal async Task EndAsync(string? fault)
    {
        _idle?.Cancel();
        _idle?.Dispose();
        _idle = null;
        if (Status == null) return;
        Status = Status with { State = "Stopping" };
        int? code = null;
        if (Child is { } process)
        {
            try
            {
                process.StandardInput.Close();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            code = process.ExitCode;
            _tree?.Dispose();
            _tree = null;
            process.Dispose();
            Child = null;
            Pipe = null;
        }
        ReleaseWarm();
        Status = Status with { State = fault == null ? "Dormant" : "Faulted", ExitCode = code,
            Reason = fault, SampledAt = DateTimeOffset.UtcNow };
    }

    internal async Task StopAsync()
    {
        await Ownership.WaitAsync().ConfigureAwait(false);
        try { if (Child != null) await EndAsync(null).ConfigureAwait(false); }
        finally { Ownership.Release(); }
    }
}

// FIFO within each depth. A waiting ancestor cannot consume capacity needed
// by its descendants. Idle processes have an independent, non-blocking cap.
internal sealed class WorkerBudget
{
    internal readonly SemaphoreSlim Warm = new(3, 3);
    private readonly ConcurrentDictionary<int, Channel<byte>> _queues = new();
    private int _failures;

    internal async Task<IDisposable> EnterAsync(int depth, CancellationToken token)
    {
        var queue = _queues.GetOrAdd(depth, level =>
        {
            var capacity = level == 0 ? 3 : 2;
            var channel = Channel.CreateBounded<byte>(capacity);
            for (var i = 0; i < capacity; i++) channel.Writer.TryWrite(0);
            return channel;
        });
        await queue.Reader.ReadAsync(token).ConfigureAwait(false);
        return new Permit(queue.Writer);
    }

    internal async Task StartAsync(WorkerSlot slot, SessionStart start, CancellationToken token)
    {
        var failures = Volatile.Read(ref _failures);
        if (failures > 0) await Task.Delay(100 << Math.Min(6, failures), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        try
        {
            await slot.StartAsync(start.Identity, start.Mode).ConfigureAwait(false);
            Interlocked.Exchange(ref _failures, 0);
        }
        catch { Interlocked.Increment(ref _failures); throw; }
    }

    private sealed class Permit(ChannelWriter<byte> writer) : IDisposable
    {
        public void Dispose() => writer.TryWrite(0);
    }
}
