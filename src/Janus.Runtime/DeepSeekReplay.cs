using System.ClientModel.Primitives;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Janus.Runtime;

// Owned by the turn's client. Keep provider-only reasoning out of the transcript and rollout.
internal sealed class DeepSeekReplay
{
    private readonly Dictionary<string, string> _byCall = new(StringComparer.Ordinal);

    private readonly Dictionary<int, (string Text, string Reasoning)> _byPosition = [];
    private int _nextPosition;

    public void Restore(JsonObject body)
    {
        if (body["messages"] is not JsonArray messages) return;
        _nextPosition = messages.Count;
        for (var i = 0; i < messages.Count; i++)
        {
            if (messages[i] is not JsonObject message || message["role"]?.GetValue<string>() != "assistant")
                continue;
            // A completion nudge can continue a Turn after a plain assistant reply.
            if (message["tool_calls"] is not JsonArray calls)
            {
                if (_byPosition.TryGetValue(i, out var prior) && message["content"] is JsonValue content
                    && content.TryGetValue<string>(out var text) && text == prior.Text)
                    message["reasoning_content"] = prior.Reasoning;
                continue;
            }
            foreach (var call in calls)
            {
                if (call?["id"]?.GetValue<string>() is { } id && _byCall.TryGetValue(id, out var reasoning))
                {
                    message["reasoning_content"] = reasoning;
                    break;
                }
            }
        }
    }

    public void Observe(PipelineMessage message)
    {
        if (message.Response is not { Status: 200 } response) return;
        var capture = new Capture(this, _nextPosition);
        if (message.BufferResponse)
            capture.Accept(response.Content.ToMemory().Span);
        else if (response.ContentStream is { } stream)
            response.ContentStream = new EventStream(stream, capture);
    }

    private sealed class Capture(DeepSeekReplay owner, int position)
    {
        private readonly StringBuilder _reasoning = new();
        private readonly StringBuilder _text = new();
        private readonly HashSet<string> _ids = new(StringComparer.Ordinal);

        public bool Finished { get; private set; }

        public void Accept(ReadOnlySpan<byte> json)
        {
            if (json.IsEmpty) return;
            if (json.SequenceEqual("[DONE]"u8)) { Finished = true; return; }
            try
            {
                if (JsonNode.Parse(json)?["choices"] is not JsonArray { Count: > 0 } choices
                    || choices[0] is not JsonObject choice) return;
                var part = choice["delta"] ?? choice["message"];
                if (part?["reasoning_content"] is JsonValue text && text.TryGetValue<string>(out var fragment))
                    _reasoning.Append(fragment);
                if (part?["content"] is JsonValue content && content.TryGetValue<string>(out var valueText))
                    _text.Append(valueText);
                if (part?["tool_calls"] is JsonArray calls)
                    foreach (var call in calls)
                        if (call?["id"]?.GetValue<string>() is { Length: > 0 } id) _ids.Add(id);

                if (choice["finish_reason"] is not null || choice["message"] is not null)
                {
                    Finished = true;
                    var value = _reasoning.ToString();
                    foreach (var id in _ids) owner._byCall[id] = value;
                    if (_ids.Count == 0 && _text.Length > 0 && value.Length > 0)
                        owner._byPosition[position] = (_text.ToString(), value);
                    _ids.Clear();
                }
            }
            catch (JsonException)
            {
                // The SDK still receives the original bytes and handles protocol errors.
            }
        }
    }

    // Observe complete SSE lines without delaying or re-encoding any bytes read by the SDK.
    private sealed class EventStream(Stream inner, Capture capture) : Stream
    {
        private readonly MemoryStream _line = new();

        private int Inspect(ReadOnlySpan<byte> bytes, int requested)
        {
            // Empty reads of a non-empty buffer are EOF. A partial SSE response is not a tool batch.
            if (bytes.IsEmpty && requested > 0 && !capture.Finished)
                throw new HttpIOException(HttpRequestError.ResponseEnded, "Incomplete chat event stream.");
            var count = bytes.Length;
            int end;
            while ((end = bytes.IndexOf((byte)'\n')) >= 0)
            {
                _line.Write(bytes[..end]);
                ReadOnlySpan<byte> line = _line.GetBuffer().AsSpan(0, (int)_line.Length);
                if (line.StartsWith("data:"u8)) capture.Accept(line[5..].Trim(" \r\n"u8));
                _line.SetLength(0);
                bytes = bytes[(end + 1)..];
            }
            _line.Write(bytes);
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer) => Inspect(buffer[..inner.Read(buffer)], buffer.Length);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            var count = await inner.ReadAsync(buffer, token).ConfigureAwait(false);
            return Inspect(buffer.Span[..count], buffer.Length);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { inner.Dispose(); _line.Dispose(); }
            base.Dispose(disposing);
        }

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
