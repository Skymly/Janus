using System.Text;
using System.Threading.Channels;

namespace Janus.Runtime;

/// <summary>Coalesce a burst before allocating a full UI snapshot. The provider's update list is unchanged.</summary>
internal sealed class StreamText : IDisposable
{
    private readonly ChannelWriter<RuntimeEvent> _writer;
    private readonly string _session, _turn, _agentId, _thoughtId;
    private readonly StringBuilder _reply = new(), _reasoning = new();
    private readonly Timer _timer;
    private readonly object _gate = new();
    private bool? _pending;

    public StreamText(ChannelWriter<RuntimeEvent> writer, string session, string turn, string agentId, string thoughtId)
    {
        (_writer, _session, _turn, _agentId, _thoughtId) = (writer, session, turn, agentId, thoughtId);
        _timer = new Timer(_ => { lock (_gate) Flush(); });
    }

    public void Append(string text, bool thought)
    {
        lock (_gate)
        {
            if (_pending is { } prior && thought != prior) Flush();
            var target = thought ? _reasoning : _reply;
            bool first = target.Length == 0;
            target.Append(text);
            if (_pending is not null) return;
            _pending = thought;
            if (first) Flush();
            else _timer.Change(75, Timeout.Infinite);
        }
    }

    // The Turn owns an unbounded channel. Flush before switching Item, retrying or reporting a terminal state.
    private void Flush()
    {
        if (_pending is not { } thought) return;
        _pending = null;
        _writer.TryWrite(thought
            ? new ReasoningEvent(_session, _turn, _thoughtId, _reasoning.ToString())
            : new AgentMessageEvent(_session, _turn, _agentId, _reply.ToString()));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _timer.Dispose();
            Flush();
        }
    }
}
