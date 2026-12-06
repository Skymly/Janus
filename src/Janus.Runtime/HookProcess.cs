using System.Diagnostics;
using System.Text;

namespace Janus.Runtime;

internal sealed record HookResult(HookOutcome Outcome, int? ExitCode = null, string? Output = null);

internal static class HookProcess
{
    internal const int DefaultTimeoutMs = 5_000;

    internal static async Task<HookResult> RunAsync(Process process, HookStage stage, byte[] input, int timeoutMs,
        int outputChars, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeoutMs);
        using var overflow = new CancellationTokenSource();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, overflow.Token);
        using var stdin = process.StandardInput.BaseStream;
        using var stdout = process.StandardOutput;
        using var stderr = process.StandardError;
        var output = new OutputBudget(outputChars, stage == HookStage.BeforeCompact);
        var io = Task.WhenAll(SendAsync(stdin, input, lifetime.Token), DrainAsync(stdout, capture: true),
            DrainAsync(stderr, capture: false), process.WaitForExitAsync(lifetime.Token));
        try
        {
            await io.WaitAsync(lifetime.Token).ConfigureAwait(false);
            lifetime.Token.ThrowIfCancellationRequested();
            var exitCode = process.ExitCode;
            var outcome = exitCode switch
            {
                0 => HookOutcome.Completed,
                2 when stage is HookStage.BeforeTurnStart or HookStage.PreToolUse => HookOutcome.Blocked,
                _ => HookOutcome.Failed
            };
            return new(outcome, exitCode, outcome == HookOutcome.Completed ? output.Text : null);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            var outcome = overflow.IsCancellationRequested ? HookOutcome.OutputLimitExceeded : HookOutcome.TimedOut;
            WorkspaceTools.TryKill(process);
            cancellationToken.ThrowIfCancellationRequested();
            return new(outcome);
        }
        catch
        {
            WorkspaceTools.TryKill(process);
            throw;
        }
        finally
        {
            // A descendant may have inherited a pipe. Close it on return and observe late I/O faults.
            _ = io.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        async Task DrainAsync(StreamReader reader, bool capture)
        {
            var buffer = new char[1024];
            while (true)
            {
                var count = await reader.ReadAsync(buffer.AsMemory(), lifetime.Token).ConfigureAwait(false);
                if (count == 0) return;
                if (output.TryAdd(buffer.AsSpan(0, count), capture)) continue;
                overflow.Cancel();
                return;
            }
        }
    }

    private static async Task SendAsync(Stream stdin, byte[] input, CancellationToken cancellationToken)
    {
        try { await stdin.WriteAsync(input.AsMemory(), cancellationToken).ConfigureAwait(false); }
        catch (IOException) { }
        finally { stdin.Close(); }
    }

    private sealed class OutputBudget(int limit, bool capture)
    {
        private readonly object _gate = new();
        private readonly StringBuilder? _text = capture ? new() : null;
        private int _count;

        internal string? Text => _text?.ToString();

        internal bool TryAdd(ReadOnlySpan<char> chars, bool captureStream)
        {
            lock (_gate)
            {
                if (chars.Length > limit - _count) return false;
                _count += chars.Length;
                if (captureStream) _text?.Append(chars);
                return true;
            }
        }
    }
}
