using System.Collections.Concurrent;
using System.Diagnostics;
using Janus.Protocols.Worker;
using Janus.Runtime;

namespace Janus.Host;

public sealed record WorkerObservation(string SessionId, Guid WorkerId, long Epoch, int Pid, string State,
    DateTimeOffset StartedAt, DateTimeOffset? Heartbeat, long PrivateBytes, long StartupMs,
    string LastPhase, int? ExitCode, string? Reason, DateTimeOffset SampledAt);

internal sealed class WorkerSupervisor(CompositeTurnEngine engine) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, WorkerSlot> _slots = new();

    internal WorkerObservation[] Snapshot() => _slots.Values.Select(s => s.Status).OfType<WorkerObservation>().ToArray();

    internal ISessionExecutor Dispatch(SessionStart start, TurnRequest request, ApprovalGate approvals,
        Func<ExecutionIdentity, RuntimeEvent, Task> publish) =>
        new ProcessSessionExecutor(_slots.GetOrAdd(request.SessionId, _ => new WorkerSlot()), engine,
            start, request, approvals, publish);

    public async ValueTask DisposeAsync() =>
        await Task.WhenAll(_slots.Values.Select(s => s.StopAsync())).ConfigureAwait(false);
}

// One slot serializes warm handoff, idle reaping and shutdown. It never takes
// the Host gate while holding a lock needed by a control message.
internal sealed class WorkerSlot
{
    internal volatile WorkerObservation? Status;
    internal readonly SemaphoreSlim Ownership = new(1);
    internal Process? Child;
    internal WorkerPipe? Pipe;
    private CancellationTokenSource? _idle;

    internal async Task StartAsync(SessionStart start)
    {
        _idle?.Cancel();
        _idle?.Dispose();
        _idle = null;
        if (Child is { HasExited: false })
        {
            Status = Status! with { Epoch = start.Identity.Epoch, State = "Running", LastPhase = "StartTurn" };
            return;
        }
        Child?.Dispose();
        var path = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Janus.Worker.exe" : "Janus.Worker");
        var launch = new ProcessStartInfo(path)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory
        };
        launch.Environment.Clear();
        foreach (var key in new[] { "SystemRoot", "WINDIR", "ComSpec", "PATH", "PATHEXT", "TEMP", "TMP", "TMPDIR",
            "USERPROFILE", "HOME", "DOTNET_ROOT", "DOTNET_PROCESSOR_COUNT", "LANG", "LOCALAPPDATA" })
            if (Environment.GetEnvironmentVariable(key) is { } value) launch.Environment[key] = value;
        if (start.Mode == "external")
            foreach (var key in new[] { "JANUS_ACP_CLIENT_COMMAND", "JANUS_ACP_CLIENT_ARGS" })
                if (Environment.GetEnvironmentVariable(key) is { } value) launch.Environment[key] = value;
        var now = DateTimeOffset.UtcNow;
        Status = new(start.Identity.SessionId, Guid.NewGuid(), start.Identity.Epoch, 0, "Starting", now,
            null, 0, 0, "Spawn", null, null, now);
        Child = Process.Start(launch) ?? throw new IOException();
        _ = Child.StandardError.BaseStream.CopyToAsync(Stream.Null);
        Status = Status with { Pid = Child.Id };
        Pipe = new WorkerPipe(Child.StandardOutput.BaseStream, Child.StandardInput.BaseStream);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ready = await Pipe.ReadAsync(timeout.Token).ConfigureAwait(false);
        if (ready.Method != "Ready" || ready.Read<int>() != Child.Id) throw new InvalidDataException();
        Status = Status with { State = "Running", LastPhase = "Ready", StartupMs = (long)(DateTimeOffset.UtcNow - now).TotalMilliseconds };
    }

    internal void Warm()
    {
        Status = Status! with { State = "Warm", SampledAt = DateTimeOffset.UtcNow };
        _idle = new();
        _ = ReapAsync(Child!, _idle.Token);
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
            process.Dispose();
            Child = null;
            Pipe = null;
        }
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
