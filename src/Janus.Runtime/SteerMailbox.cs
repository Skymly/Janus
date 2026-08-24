namespace Janus.Runtime;

public sealed class SteerMailbox
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _messages = new();

    public void Post(string text) => _messages.Enqueue(text);

    public IReadOnlyList<string> Drain()
    {
        var drained = new List<string>();
        while (_messages.TryDequeue(out var text))
        {
            drained.Add(text);
        }

        return drained;
    }
}
