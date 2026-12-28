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

    public void AssertSame<T>(string threadId, Func<Janus.Ahp.Session, T> field) =>
        Assert.Equal(field(A.FindSession(threadId)!), field(B.FindSession(threadId)!));

    public void Dispose()
    {
        A.Dispose();
        B.Dispose();
    }
}
