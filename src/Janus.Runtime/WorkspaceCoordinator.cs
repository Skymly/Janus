using System.Collections.Concurrent;

namespace Janus.Runtime;

internal interface IWorkspaceScan : IDisposable
{
    bool ReuseCache { get; }
    bool Interrupted { get; }
    bool Finish();
}

internal interface IWorkspaceCoordinator
{
    ValueTask<IDisposable> AcquireAsync(string canonicalFullPath, CancellationToken cancellationToken);
    Task<IDisposable?> ReserveAsync(string root, CancellationToken token);
    IWorkspaceScan? TryScan(string root, VerificationInputs? pass = null);
}

internal sealed partial class WorkspaceCoordinator : IWorkspaceCoordinator
{
    // One namespace for overlapping roots, including reviews outside a Turn.
    internal static WorkspaceCoordinator Local { get; } = new();
    internal static IWorkspaceCoordinator Current { get; set; } = Local;

    private readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public async ValueTask<IDisposable> AcquireAsync(string canonicalFullPath, CancellationToken cancellationToken)
    {
        var gate = Locks.GetOrAdd(Path.GetFullPath(canonicalFullPath), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Releaser(gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? _held = gate;
        public void Dispose() => Interlocked.Exchange(ref _held, null)?.Release();
    }
}
