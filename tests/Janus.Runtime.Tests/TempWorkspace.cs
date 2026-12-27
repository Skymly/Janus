namespace Janus.Runtime.Tests;

internal sealed class TempWorkspace : IDisposable
{
    public string FullName { get; } = Directory.CreateTempSubdirectory("janus-test-").FullName;
    public void Dispose() => Directory.Delete(FullName, recursive: true);
}
