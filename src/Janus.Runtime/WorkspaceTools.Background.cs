using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Janus.Runtime;

public sealed partial class WorkspaceTools : IDisposable
{
    private const int MaxActiveBackgroundJobs = 6;
    private readonly ConcurrentDictionary<string, BackgroundCommandJob> _backgroundJobs = new(StringComparer.Ordinal);
    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        // A launch draining an existing scan may race disposal. Only the
        // caller that removes a job owns its process and exit watcher.
        foreach (var id in _backgroundJobs.Keys)
            if (_backgroundJobs.TryRemove(id, out var job)) job.StopAndDispose();

        if (_scratch.IsValueCreated) _scratch.Value.Dispose();
    }

    [Description("Start a long-running shell command in the background (for builds, watchers, or local servers). Returns a jobId for ReadBackgroundCommand and StopBackgroundCommand.")]
    public async Task<string> StartBackgroundCommandAsync(string command)
    {
        if (_request.Mode.Name == "coding" && _request.WorkMode is { AllowRunCommand: false })
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "Background commands are unavailable in this work mode.";
        }

        if (string.IsNullOrWhiteSpace(command))
        {
            Reports.NotStarted++;
            _toolOutcome = ToolOutcome.Failed;
            return "Command cannot be empty.";
        }

        if (UnsafeCmdInput(command))
            return await RejectCommandAsync(command, "cmd.exe requires a single line. Use RunScript for PowerShell syntax or RunProcess with arguments[].");
        var runningCount = _backgroundJobs.Values.Count(j => j.IsRunning);
        if (runningCount >= MaxActiveBackgroundJobs)
        {
            Reports.NotStarted++;
            _toolOutcome = ToolOutcome.Failed;
            return $"Too many active background commands ({runningCount}/{MaxActiveBackgroundJobs}). Stop an existing job first.";
        }

        var approvalId = Guid.NewGuid().ToString("N");
        var itemId = OperationId + ":cmd";
        var ctx = new ApprovalContext(
            ApprovalKind.RunCommand,
            "[Background] " + command,
            _request.Workspace,
            Command: command);
        var (allowed, denial) = await ApproveAsync(ctx, approvalId).ConfigureAwait(false);
        if (!allowed)
        {
            Reports.Declined++;
            _toolOutcome = ToolOutcome.Declined;
            await _emit(new CommandExecutionEvent(
                _request.SessionId, _request.TurnId, itemId, command, CommandExecutionStatus.Declined, denial ?? string.Empty)).ConfigureAwait(false);
            return denial ?? "User declined the background command.";
        }

        var start = CreateShellStartInfo(command);
        var reservation = await WorkspaceSampling.ReserveAsync(start.WorkingDirectory, _cancellationToken).ConfigureAwait(false);
        Process? process;
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            process = StartProcess(start);
        }
        catch (Exception ex)
        {
            reservation?.Dispose();
            Reports.NotStarted++;
            _toolOutcome = ToolOutcome.Failed;
            await _emit(new CommandExecutionEvent(
                _request.SessionId, _request.TurnId, itemId, command, CommandExecutionStatus.Failed, ex.Message)).ConfigureAwait(false);
            return "Failed to start background command: " + ex.Message;
        }

        if (process is null)
        {
            reservation?.Dispose();
            Reports.NotStarted++;
            _toolOutcome = ToolOutcome.Failed;
            await _emit(new CommandExecutionEvent(_request.SessionId, _request.TurnId, itemId, command,
                CommandExecutionStatus.Failed, "[启动失败]"));
            return "Failed to start background command.";
        }

        HasProcess = HasBackgroundLaunch = HasShell = true;
        if (reservation != null && Checks.HasCases) Checks.AwaitingBackground = true;
        RecheckAfterBatch |= Checks.HasCases;
        var jobId = "bg-" + Guid.NewGuid().ToString("N")[..8];
        var job = new BackgroundCommandJob(jobId, itemId, "[后台] " + command, process, _limits.CommandOutputChars * 2, reservation);
        job.StartReading();
        _backgroundJobs[jobId] = job;
        if (Volatile.Read(ref _disposed) != 0)
        {
            if (_backgroundJobs.TryRemove(jobId, out var removed)) removed.StopAndDispose();
            throw new ObjectDisposedException(nameof(WorkspaceTools));
        }

        await _emit(new CommandExecutionEvent(
            _request.SessionId, _request.TurnId, itemId, job.Command, CommandExecutionStatus.Running, string.Empty)).ConfigureAwait(false);

        return JsonSerializer.Serialize(new { jobId, status = "running", command });
    }

    [Description("Read incremental output and status of a background command started by StartBackgroundCommand.")]
    public async Task<string> ReadBackgroundCommandAsync(string jobId, int waitMs = 1000)
    {
        if (string.IsNullOrWhiteSpace(jobId) || !_backgroundJobs.TryGetValue(jobId.Trim(), out var job))
        {
            _toolOutcome = ToolOutcome.Failed;
            return $"Background job '{jobId}' not found.";
        }

        var delay = Math.Clamp(waitMs, 0, 15_000);
        if (delay > 0 && job.IsRunning)
        {
            await job.WaitForActivityOrExitAsync(delay, _cancellationToken).ConfigureAwait(false);
        }

        var snapshot = job.DrainOutput(_limits.CommandOutputChars);
        if (!snapshot.IsRunning && job.TryMarkCompletionEmitted())
        {
            Reports.Exited(snapshot.ExitCode);
            RecheckAfterBatch |= Checks.HasCases;
            var status = snapshot.ExitCode == 0 ? CommandExecutionStatus.Completed : CommandExecutionStatus.Failed;
            await _emit(new CommandExecutionEvent(
                _request.SessionId, _request.TurnId, job.ItemId, job.Command, status, $"[自然退出 {snapshot.ExitCode}]\n" + Truncate(job.FullOutputSnapshot(), _limits.CommandOutputChars))).ConfigureAwait(false);
        }

        return JsonSerializer.Serialize(new
        {
            jobId = job.JobId,
            status = snapshot.IsRunning ? "running" : (snapshot.ExitCode == 0 ? "completed" : "failed"),
            exitCode = snapshot.ExitCode,
            output = snapshot.Delta
        });
    }

    [Description("Stop a running background command and terminate its entire process tree.")]
    public async Task<string> StopBackgroundCommandAsync(string jobId)
    {
        if (string.IsNullOrWhiteSpace(jobId) || !_backgroundJobs.TryRemove(jobId.Trim(), out var job))
        {
            _toolOutcome = ToolOutcome.Failed;
            return $"Background job '{jobId}' not found.";
        }

        return await FinishJob(job, "StopBackgroundCommand");
    }

    internal async Task FinishJobsAsync()
    {
        foreach (var id in _backgroundJobs.Keys)
            if (_backgroundJobs.TryRemove(id, out var job)) await FinishJob(job, "Turn");
    }

    private async Task<string> FinishJob(BackgroundCommandJob job, string initiator)
    {
        RecheckAfterBatch |= Checks.HasCases;
        var (output, requested, exitCode) = job.StopAndCollect(_limits.CommandOutputChars);
        var reason = requested ? $"主动停止 · {initiator}" : "自然退出";
        var status = requested ? "stopped" : exitCode == 0 ? "completed" : "failed";
        if (job.TryMarkCompletionEmitted())
        {
            if (requested) Reports.Stopped++;
            else Reports.Exited(exitCode);
            await _emit(new CommandExecutionEvent(
                _request.SessionId, _request.TurnId, job.ItemId, job.Command,
                requested ? CommandExecutionStatus.Aborted : status == "failed" ? CommandExecutionStatus.Failed : CommandExecutionStatus.Completed,
                $"[{reason} · exit {exitCode?.ToString() ?? "?"}]\n" + output)).ConfigureAwait(false);
        }

        return JsonSerializer.Serialize(new { jobId = job.JobId, status, exitCode, stoppedBy = requested ? initiator : null, output });
    }

    private ProcessStartInfo ProcessStart(string executable)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = WorkspacePath.CanonicalDirectory(_request.Workspace),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.Environment["JANUS_TURN_TEMP"] = ScratchRoot;
        return start;
    }

    private ProcessStartInfo CreateShellStartInfo(string command)
    {
        var start = ProcessStart(OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh");
        if (OperatingSystem.IsWindows())
        {
            start.Arguments = "/d /c " + command;
        }
        else
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(command);
        }

        return start;
    }

    private sealed class BackgroundCommandJob(string jobId, string itemId, string command, Process process, int maxBufferChars,
        WorkspaceSampling.Reservation? reservation)
    {
        private readonly object _lock = new();
        private readonly StringBuilder _buffer = new();
        private int _readCursor;
        private int _completionEmitted;
        private TaskCompletionSource<bool> _activitySignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task? _exit;
        private Task? _stdoutTask;
        private Task? _stderrTask;

        public string JobId => jobId;
        public string ItemId => itemId;
        public string Command => command;

        public bool IsRunning
        {
            get
            {
                try
                {
                    if (!process.HasExited) return true;
                    reservation?.Dispose();
                    return false;
                }
                catch { return false; }
            }
        }

        public void StartReading()
        {
            if (reservation != null) _exit = ReleaseOnExitAsync(reservation);
            _stdoutTask = Task.Run(() => PumpAsync(process.StandardOutput));
            _stderrTask = Task.Run(() => PumpAsync(process.StandardError));
        }

        // Natural exit must unblock scans even when the model never reads
        // this job again. Turn cancellation is not proof of process exit.
        private async Task ReleaseOnExitAsync(WorkspaceSampling.Reservation held)
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            held.Dispose();
        }

        private async Task DisposeProcessAsync()
        {
            // A kill request or a timed out wait does not release a reservation.
            if (_exit != null) await _exit.ConfigureAwait(false);
            process.Dispose();
        }

        public bool TryMarkCompletionEmitted() =>
            Interlocked.Exchange(ref _completionEmitted, 1) == 0;

        public async Task WaitForActivityOrExitAsync(int waitMs, CancellationToken ct)
        {
            Task signal;
            lock (_lock)
            {
                if (_readCursor < _buffer.Length || !IsRunning)
                {
                    return;
                }

                signal = _activitySignal.Task;
            }

            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            delayCts.CancelAfter(waitMs);
            try
            {
                var exitTask = process.WaitForExitAsync(delayCts.Token);
                await Task.WhenAny(signal, exitTask, Task.Delay(waitMs, delayCts.Token)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        public (bool IsRunning, int? ExitCode, string Delta) DrainOutput(int maxChars)
        {
            var running = IsRunning;
            int? exitCode = null;
            if (!running)
            {
                try { exitCode = process.ExitCode; }
                catch { exitCode = null; }
            }

            string delta;
            lock (_lock)
            {
                if (_readCursor >= _buffer.Length)
                {
                    delta = string.Empty;
                }
                else
                {
                    var available = _buffer.Length - _readCursor;
                    var take = Math.Min(available, maxChars);
                    delta = _buffer.ToString(_readCursor, take);
                    _readCursor += take;
                    if (available > take)
                    {
                        delta += "\n(truncated)";
                        _readCursor = _buffer.Length;
                    }
                }
            }

            return (running, exitCode, delta);
        }

        public string FullOutputSnapshot()
        {
            lock (_lock)
            {
                return _buffer.ToString();
            }
        }

        public (string Output, bool Requested, int? ExitCode) StopAndCollect(int maxChars)
        {
            var requested = IsRunning;
            if (requested) TryKill(process);
            try { process.WaitForExit(500); } catch (InvalidOperationException) { }
            var exit = IsRunning ? (int?)null : process.ExitCode;
            WaitReadersBriefly();
            var output = Truncate(FullOutputSnapshot(), maxChars);
            _ = DisposeProcessAsync();
            return (output, requested, exit);
        }

        public void StopAndDispose()
        {
            TryKill(process);
            _ = DisposeProcessAsync();
        }

        private void WaitReadersBriefly()
        {
            try
            {
                var tasks = new[] { _stdoutTask, _stderrTask }.Where(t => t is not null).Cast<Task>().ToArray();
                if (tasks.Length > 0)
                {
                    Task.WhenAll(tasks).Wait(TimeSpan.FromMilliseconds(500));
                }
            }
            catch
            {
            }
        }

        private async Task PumpAsync(StreamReader reader)
        {
            var pipe = new CommandOutput(reader);
            var chunk = new char[1024];
            try
            {
                while (true)
                {
                    var read = await pipe.ReadAsync(chunk).ConfigureAwait(false);
                    if (read == 0) break;
                    lock (_lock)
                    {
                        if (_buffer.Length < maxBufferChars)
                        {
                            var toAppend = Math.Min(read, maxBufferChars - _buffer.Length);
                            _buffer.Append(chunk, 0, toAppend);
                        }

                        var prev = _activitySignal;
                        _activitySignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        prev.TrySetResult(true);
                    }
                }
            }
            catch
            {
            }
        }
    }
}
