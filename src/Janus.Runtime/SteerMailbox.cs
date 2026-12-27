namespace Janus.Runtime;

public sealed class SteerMailbox
{
    private readonly object _gate = new();
    private readonly List<(string Id, string Text)> _messages = [];
    private readonly HashSet<string> _seen = [];
    private readonly List<string> _consumed = [];
    private bool _closed;

    public void Post(string text) => Post(string.Empty, text);
    public void Post(string id, string text) => TryPost(id, text);

    internal bool TryPost(string id, string text)
    {
        lock (_gate)
        {
            if (_closed) return false;
            if (string.IsNullOrWhiteSpace(id) || _seen.Add(id)) _messages.Add((id, text));
            return true;
        }
    }

    // Race the last model response against new submissions under a single lock.
    internal bool TryFinish()
    {
        lock (_gate)
        {
            if (_messages.Count != 0) return false;
            _closed = true;
            return true;
        }
    }

    public IReadOnlyList<string> Drain() => DrainWithIds().Select(m => m.Text).ToArray();

    internal IReadOnlyList<(string Id, string Text)> DrainWithIds()
    {
        lock (_gate)
        {
            var result = _messages.ToArray();
            foreach (var message in result)
                if (!string.IsNullOrWhiteSpace(message.Id)) _consumed.Add(message.Id);
            _messages.Clear();
            return result;
        }
    }

    internal string[] TakeConsumed()
    {
        lock (_gate)
        {
            var result = _consumed.ToArray();
            _consumed.Clear();
            return result;
        }
    }
}
