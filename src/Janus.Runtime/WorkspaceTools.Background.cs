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

        foreach (var job in _backgroundJobs.Values)
        {
            job.StopAndDispose();
        }

        _backgroundJobs.Clear();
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
            _toolOutcome = ToolOutcome.Failed;
            return "Command cannot be empty.";
        }

        var runningCount = _backgroundJobs.Values.Count(j => j.IsRunning);
        if (runningCount >= MaxActiveBackgroundJobs)
        {
            _toolOutcome = ToolOutcome.Failed;
            return $"Too many active background commands ({runningCount}/{MaxActiveBackgroundJobs}). Stop an existing job first.";
        }

        var approvalId = Guid.NewGuid().ToString("N");
        var itemId = approvalId + ":cmd";
        var ctx = new ApprovalContext(
            ApprovalKind.RunCommand,
            "[Background] " + command,
            _request.Workspace,
            Command: command);
        var (allowed, denial) = await ApproveAsync(ctx, approvalId).ConfigureAwait(false);
        if (!allowed)
        {
            _toolOutcome = ToolOutcome.Declined;
            await _emit(new CommandExecutionEvent(
                _request.ThreadId, _request.TurnId, itemId, command, CommandExecutionStatus.Declined, denial ?? string.Empty)).ConfigureAwait(false);
            return denial ?? "User declined the background command.";
        }

        var start = CreateShellStartInfo(command);
        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Exception ex)
        {
            _toolOutcome = ToolOutcome.Failed;
            await _emit(new CommandExecutionEvent(
                _request.ThreadId, _request.TurnId, itemId, command, CommandExecutionStatus.Failed, ex.Message)).ConfigureAwait(false);
            return "Failed to start background command: " + ex.Message;
        }

        if (process is null)
        {
            _toolOutcome = ToolOutcome.Failed;
            return "Failed to start background command.";
        }

        var jobId = "bg-" + Guid.NewGuid().ToString("N")[..8];
        var job = new BackgroundCommandJob(jobId, itemId, command, process, _limits.CommandOutputChars * 2);
        _backgroundJobs[jobId] = job;
        job.StartReading();

        await _emit(new CommandExecutionEvent(
            _request.ThreadId, _request.TurnId, itemId, command, CommandExecutionStatus.Running, string.Empty)).ConfigureAwait(false);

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
            var status = snapshot.ExitCode == 0 ? CommandExecutionStatus.Completed : CommandExecutionStatus.Failed;
            await _emit(new CommandExecutionEvent(
                _request.ThreadId, _request.TurnId, job.ItemId, job.Command, status, Truncate(job.FullOutputSnapshot(), _limits.CommandOutputChars))).ConfigureAwait(false);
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

        var output = job.StopAndCollect(_limits.CommandOutputChars);
        if (job.TryMarkCompletionEmitted())
        {
            await _emit(new CommandExecutionEvent(
                _request.ThreadId, _request.TurnId, job.ItemId, job.Command, CommandExecutionStatus.Completed,
                string.IsNullOrEmpty(output) ? "(stopped)" : output)).ConfigureAwait(false);
        }

        return JsonSerializer.Serialize(new { jobId = job.JobId, status = "stopped", output });
    }

    private ProcessStartInfo CreateShellStartInfo(string command)
    {
        var start = new ProcessStartInfo
        {
            WorkingDirectory = WorkspacePath.CanonicalDirectory(_request.Workspace),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (OperatingSystem.IsWindows())
        {
            start.FileName = "cmd.exe";
            start.Arguments = "/c " + command;
        }
        else
        {
            start.FileName = "/bin/sh";
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(command);
        }

        return start;
    }

    private sealed class BackgroundCommandJob(string jobId, string itemId, string command, Process process, int maxBufferChars)
    {
        private readonly object _lock = new();
        private readonly StringBuilder _buffer = new();
        private int _readCursor;
        private int _completionEmitted;
        private TaskCompletionSource<bool> _activitySignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task? _stdoutTask;
        private Task? _stderrTask;

        public string JobId => jobId;
        public string ItemId => itemId;
        public string Command => command;

        public bool IsRunning
        {
            get
            {
                try { return !process.HasExited; }
                catch { return false; }
            }
        }

        public void StartReading()
        {
            _stdoutTask = Task.Run(() => PumpAsync(process.StandardOutput));
            _stderrTask = Task.Run(() => PumpAsync(process.StandardError));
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

        public string StopAndCollect(int maxChars)
        {
            TryKill(process);
            WaitReadersBriefly();
            var output = Truncate(FullOutputSnapshot(), maxChars);
            process.Dispose();
            return output;
        }

        public void StopAndDispose()
        {
            TryKill(process);
            try { process.Dispose(); }
            catch { }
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
            var chunk = new char[1024];
            try
            {
                while (true)
                {
                    var read = await reader.ReadAsync(chunk, 0, chunk.Length).ConfigureAwait(false);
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
