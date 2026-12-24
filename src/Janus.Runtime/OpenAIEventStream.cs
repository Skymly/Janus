using System.ClientModel.Primitives;
using System.Diagnostics;
using System.Net.ServerSentEvents;
using System.Text.Json;

namespace Janus.Runtime;

/// <summary>
/// The SDK flattens choices[0], ignores some error/legacy deltas, and throws
/// before exposing usage on vendor-specific finishes. Check those fields before
/// that conversion. Relay one SSE event at a time, including usage on failure.
/// </summary>
internal sealed class OpenAIEventStream(Stream inner) : Stream
{
    private readonly AttemptCounter? _attempt = AttemptCounter.Current;
    private IAsyncEnumerator<SseItem<byte[]>>? _frames;
    private ReadOnlyMemory<byte> _pending;
    private string? _completionId;
    private Exception? _failure;
    private bool _finished;

    internal static void Observe(PipelineMessage message)
    {
        if (!message.BufferResponse && message.Response is { Status: 200, ContentStream: { } stream } response &&
            stream is not OpenAIEventStream)
            response.ContentStream = new OpenAIEventStream(stream);
    }

    private byte[] Frame(string eventType, ReadOnlySpan<byte> data)
    {
        if (eventType == "error") Invalid();
        if (data.SequenceEqual("[DONE]"u8))
        {
            if (_failure != null) throw _failure;
            return "data: [DONE]\n\n"u8.ToArray();
        }
        if (data.IsEmpty && eventType != "error") return [];

        JsonElement root = default;
        try
        {
            root = JsonElement.Parse(data, new() { AllowDuplicateProperties = false });
            CheckEvent(root);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or FormatException)
        {
            // A malformed field must fail the response, but throwing out of the
            // parser callback would also discard any subsequent usage report.
            Invalid();
        }
        if (_failure != null)
        {
            // DeepSeek carries usage on the terminal choice; other routes may
            // follow with a choices:[] report. Never forward the invalid delta.
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return [];
            data = JsonSerializer.SerializeToUtf8Bytes(new { id = _completionId, choices = Array.Empty<object>(), usage });
        }
        else
        {
            // Some providers stream deltas that the SDK buffers or drops.
            // Signal transport activity without passing any frame contents.
            _attempt?.OnFrame?.Invoke();
            if (data.Contains((byte)'\n'))
                data = JsonSerializer.SerializeToUtf8Bytes(root);
        }
        return [.. "data: "u8, .. data, (byte)'\n', (byte)'\n'];
    }

    private static bool Present(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null;

    private static bool MisplacedTool(JsonElement obj) =>
        Present(obj, "tool_calls") || Present(obj, "function_call");

    private void Invalid() => _failure = new IncompleteResponseException("响应包含错误或不一致的选择");

    private void CheckEvent(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || Present(root, "error") || MisplacedTool(root) ||
            Present(root, "delta") || Present(root, "finish_reason") ||
            root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object && MisplacedTool(message) ||
            root.TryGetProperty("base_resp", out var status) && status.ValueKind == JsonValueKind.Object &&
            status.TryGetProperty("status_code", out var code) && code.GetInt32() != 0)
        {
            Invalid();
            return;
        }
        if (root.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } value)
        {
            _completionId ??= value;
            if (value != _completionId) Invalid();
        }
        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() > 1)
            Invalid();
        else if (choices.GetArrayLength() == 1) CheckChoice(choices[0]);
    }

    private static bool OptionalString(JsonElement obj, string key) =>
        !obj.TryGetProperty(key, out var value) || value.ValueKind is JsonValueKind.String or JsonValueKind.Null;

    private static bool ValidToolDelta(JsonElement tool)
    {
        if (!tool.TryGetProperty("index", out var slot) || !slot.TryGetInt32(out var i) || i < 0 ||
            tool.TryGetProperty("type", out var type) && type.GetString() is not (null or "function") ||
            !OptionalString(tool, "id")) return false;
        return !tool.TryGetProperty("function", out var function) || function.ValueKind == JsonValueKind.Null ||
            function.ValueKind == JsonValueKind.Object && OptionalString(function, "name") && OptionalString(function, "arguments");
    }

    private void CheckChoice(JsonElement choice)
    {
        if (Present(choice, "error") || Present(choice, "message") || MisplacedTool(choice) ||
            choice.TryGetProperty("index", out var index) && index.GetInt32() != 0)
            Invalid();
        if (choice.TryGetProperty("content_filter_results", out var filters) &&
            filters.ValueKind == JsonValueKind.Object && filters.EnumerateObject().Any(f =>
                f.Value.ValueKind == JsonValueKind.Object && f.Value.TryGetProperty("filtered", out var flag) && flag.GetBoolean()))
            _failure = new IncompleteResponseException("内容被过滤");
        if (_finished)
        {
            // Some compatible endpoints append asynchronous filter annotations.
            // No further content, tool fragment or second finish is legal here.
            if (filters.ValueKind != JsonValueKind.Object || Present(choice, "finish_reason") ||
                choice.EnumerateObject().Any(p => p.Name is not ("index" or "delta" or "finish_reason" or
                    "content_filter_results" or "content_filter_offsets")) ||
                choice.TryGetProperty("delta", out var tail) && tail.ValueKind != JsonValueKind.Null &&
                tail.EnumerateObject().Any())
                Invalid();
            return;
        }
        if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind != JsonValueKind.Null)
        {
            // The SDK can silently discard malformed text or reasoning alongside
            // a valid tool. Only a complete Chat Completions delta can authorize it.
            if (Present(delta, "function_call") || Present(delta, "refusal") || Present(delta, "error") || Present(delta, "finish_reason") ||
                !OptionalString(delta, "content") || !OptionalString(delta, "reasoning_content") ||
                delta.TryGetProperty("role", out var role) && role.GetString() is not (null or "assistant"))
                Invalid();
            if (delta.TryGetProperty("tool_calls", out var tools) && tools.ValueKind != JsonValueKind.Null)
                foreach (var tool in tools.EnumerateArray())
                    if (!ValidToolDelta(tool)) Invalid();
        }
        if (!choice.TryGetProperty("finish_reason", out var reason) || reason.GetString() is not { } finish) return;
        _finished = true;
        _failure ??= finish switch
        {
            "stop" or "tool_calls" => null,
            "aborted" or "insufficient_system_resource" =>
                new HttpIOException(HttpRequestError.ResponseEnded, "Model interrupted the response."),
            "length" => new IncompleteResponseException("达到输出长度上限"),
            "content_filter" => new IncompleteResponseException("内容被过滤"),
            _ => new IncompleteResponseException("结束原因无效")
        };
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        ReadAsync(buffer.AsMemory(offset, count), token).AsTask();

    // Let transport failures cross the SDK back to the Turn's retry loop
    // without a Just My Code stop at this await.
    [DebuggerNonUserCode]
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        if (buffer.IsEmpty) return 0;
        token.ThrowIfCancellationRequested();
        if (_frames == null)
        {
            _attempt?.OnRead?.Invoke(0); // body observable; no bytes received yet
            Stream body = _attempt == null ? inner : new BodyReader(inner,_attempt);
            _frames = SseParser.Create<byte[]>(body, Frame).EnumerateAsync(token).GetAsyncEnumerator();
        }
        while (_pending.IsEmpty)
        {
            try
            {
                if (!await _frames.MoveNextAsync().ConfigureAwait(false))
                {
                    if (_failure != null) throw _failure;
                    return 0;
                }
                _pending = _frames.Current.Data;
            }
            catch (Exception ex) when (!token.IsCancellationRequested && _failure is IncompleteResponseException &&
                ex is IOException or HttpRequestException or TimeoutException or OperationCanceledException)
            {
                // A transport failure while draining usage must not turn a
                // definitive semantic failure into a retryable interruption.
                throw _failure;
            }
            catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
            {
                // System.ClientModel cancels its own token on read timeout.
                throw new TimeoutException("Timed out reading the model response stream.", ex);
            }
            catch (Exception ex) when (ex is InvalidOperationException or JsonException or FormatException)
            {
                throw new IncompleteResponseException("响应格式无效");
            }
        }
        var count = Math.Min(buffer.Length, _pending.Length);
        _pending[..count].CopyTo(buffer);
        _pending = _pending[count..];
        return count;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _frames?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            _frames = null;
            inner.Dispose();
        }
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

    // Meter the parser's existing reads, not the reserialized frames sent to
    // the SDK. No prefetch, second read, buffering or retained payload.
    private sealed class BodyReader(Stream source,AttemptCounter attempt) : Stream
    {
        private int Observed(int count)
        {
            if (count > 0) attempt.OnRead?.Invoke(count);
            return count;
        }
        public override int Read(byte[] buffer,int offset,int count) => Observed(source.Read(buffer,offset,count));
        public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken token) =>
            ReadAsync(buffer.AsMemory(offset,count),token).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default) =>
            Observed(await source.ReadAsync(buffer,token).ConfigureAwait(false));
        public override bool CanRead => source.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count) => throw new NotSupportedException();
    }
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
