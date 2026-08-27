using Janus.Host;

namespace Janus.Host.Tests;

internal sealed class DualClient : IDisposable
{
    public DualClient(JanusHost host)
    {
        A = host.Subscribe();
        B = host.Subscribe();
    }

    public InProcessAhpClient A { get; }

    public InProcessAhpClient B { get; }

    public void AssertSame<T>(string threadId, Func<Janus.Ahp.Thread, T> field) =>
        Assert.Equal(field(A.FindThread(threadId)!), field(B.FindThread(threadId)!));

    public void Dispose()
    {
        A.Dispose();
        B.Dispose();
    }
}
