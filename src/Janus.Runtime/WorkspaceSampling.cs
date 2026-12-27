using System.Runtime.CompilerServices;

namespace Janus.Runtime;

// FILE_SHARE_DELETE does not allow every rename over an open target, and
// even a fully shared reader conflicts with a subsequent exclusive open.
// Coordinate passive scans with the background processes we actually launch.
// Only bookkeeping takes the lock. Never wait for a scan or a process under it.
internal static class WorkspaceSampling
{
    private static readonly Lock Gate = new();
    private static readonly HashSet<Scan> Scans = [];
    private static readonly HashSet<Reservation> Commands = [];
    private static readonly Scan Uncoordinated = new("", true);
    // A pass can reuse measurements across multiple scopes. Do not retain a
    // finished pass or flush unrelated workspaces' bounded sampling budgets.
    private static readonly ConditionalWeakTable<VerificationInputs, string> CachedRoots = new();

    internal sealed class Scan(string root, bool reuseCache) : IDisposable
    {
        internal string Root => root;
        internal bool ReuseCache => reuseCache;
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _interrupted;
        internal bool Interrupted => _interrupted;

        internal Task Interrupt()
        {
            _interrupted = true;
            return _closed.Task;
        }

        // Called only after closing *all* handles, including enumerators.
        // Either publication wins, or a command wins and this result is discarded.
        internal bool Finish()
        {
            if (!OperatingSystem.IsWindows()) return true;
            lock (Gate)
            {
                if (Scans.Remove(this)) _closed.TrySetResult();
                return !_interrupted;
            }
        }

        public void Dispose() => Finish();
    }

    internal sealed class Reservation(string root) : IDisposable
    {
        internal string Root => root;

        public void Dispose()
        {
            lock (Gate) Commands.Remove(this);
        }
    }

    internal static Scan? TryScan(string root, VerificationInputs? pass = null)
    {
        if (!OperatingSystem.IsWindows()) return Uncoordinated;
        lock (Gate)
        {
            if (Commands.Any(c => WorkspacePath.PathsOverlap(c.Root, root))) return null;
            bool reuse = true;
            if (pass != null)
            {
                reuse = CachedRoots.TryGetValue(pass, out var previous) && previous == root;
                if (!reuse) CachedRoots.AddOrUpdate(pass, root);
            }
            var scan = new Scan(root, reuse);
            Scans.Add(scan);
            return scan;
        }
    }

    internal static async Task<Reservation?> ReserveAsync(string root, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) return null;
        token.ThrowIfCancellationRequested();
        var command = new Reservation(root);
        Task[] draining;
        lock (Gate)
        {
            // Reserve before waiting, so no new reader can slip in. Multiple
            // commands may run together. Each owns its own reservation until exit.
            Commands.Add(command);
            foreach (var (pass, cached) in CachedRoots)
                if (WorkspacePath.PathsOverlap(cached, root)) CachedRoots.Remove(pass);
            draining = Scans.Where(s => WorkspacePath.PathsOverlap(s.Root, root))
                .Select(s => s.Interrupt()).ToArray();
        }
        try
        {
            await Task.WhenAll(draining).WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }
}
