using System.Threading.Channels;

namespace Janus.Runtime;

public sealed class SteerMailbox
{
    private readonly object _gate = new();
    private readonly Channel<(string Id, string Text)> _messages =
        Channel.CreateBounded<(string, string)>(new BoundedChannelOptions(128) { SingleReader = true });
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
            if (_seen.Contains(id)) return true;
            if (!_messages.Writer.TryWrite((id, text))) return false;
            if (!string.IsNullOrWhiteSpace(id)) _seen.Add(id);
            return true;
        }
    }

    // Race the last model response against new submissions under a single lock.
    internal bool TryFinish()
    {
        lock (_gate)
        {
            if (_messages.Reader.TryPeek(out _)) return false;
            _closed = true;
            _messages.Writer.TryComplete();
            return true;
        }
    }

    public IReadOnlyList<string> Drain() => DrainWithIds().Select(m => m.Text).ToArray();

    internal IReadOnlyList<(string Id, string Text)> DrainWithIds()
    {
        lock (_gate)
        {
            var result = new List<(string Id, string Text)>();
            while (_messages.Reader.TryRead(out var message))
            {
                result.Add(message);
                if (!string.IsNullOrWhiteSpace(message.Id)) _consumed.Add(message.Id);
            }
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
