using System.Collections.Concurrent;

namespace Janus.Runtime;

internal static class WorkspacePathLock
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    internal static async ValueTask<Releaser> AcquireAsync(string canonicalFullPath, CancellationToken cancellationToken)
    {
        var gate = Locks.GetOrAdd(canonicalFullPath, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Releaser(gate);
    }

    internal readonly struct Releaser(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
