namespace Janus.Runtime;

public sealed class SteerMailbox
{
    private sealed record Message(string Id, string Text);
    private readonly System.Collections.Concurrent.ConcurrentQueue<Message> _messages = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _seen = new();

    public void Post(string text) => Post(string.Empty, text);

    public void Post(string id, string text)
    {
        if (!string.IsNullOrWhiteSpace(id) && !_seen.TryAdd(id, 0))
        {
            return;
        }

        _messages.Enqueue(new Message(id, text));
    }

    public IReadOnlyList<string> Drain()
    {
        var drained = new List<string>();
        while (_messages.TryDequeue(out var message))
        {
            drained.Add(message.Text);
        }

        return drained;
    }

    internal IReadOnlyList<(string Id, string Text)> DrainWithIds()
    {
        var drained = new List<(string Id, string Text)>();
        while (_messages.TryDequeue(out var message))
        {
            drained.Add((message.Id, message.Text));
        }

        return drained;
    }
}
