using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

public readonly record struct StreamLayer(long Count, long? FirstMs, long? LastMs, long MaxGapMs);

// Counts refer to the logical messages before SDK serialization. No prompt text,
// arguments, hashes, tool names or identifiers cross the diagnostic boundary.
public sealed record PromptPrefix(int PreviousMessages, int SharedMessages, int? FirstChangedMessage, string Change);

internal sealed class PromptPrefixTracker
{
    private ChatMessage[]? _previous;
    private string? _instructions;
    private AITool[] _tools = [];

    internal PromptPrefix? Observe(IReadOnlyList<ChatMessage> messages, ChatOptions options)
    {
        var prior = _previous;
        var instructionsChanged = _instructions != options.Instructions;
        var toolsChanged = !_tools.SequenceEqual(options.Tools ?? []);
        _instructions = options.Instructions;
        _tools = options.Tools?.ToArray() ?? [];
        _previous = messages.ToArray();
        if (prior == null) return null;
        // Canonical messages are immutable within the loop. A projection can also
        // recreate an equivalent tool result, so compare that payload by value.
        var shared = 0;
        while (shared < prior.Length && shared < messages.Count && Same(prior[shared],messages[shared])) shared++;
        var change = instructionsChanged ? "instructions" : toolsChanged ? "tools" :
            shared == prior.Length ? shared == messages.Count ? "same" : "append" :
            shared == messages.Count ? "shorter" :
            prior[shared].Role == ChatRole.Tool ? "tool_result" : "message";
        return new(prior.Length,shared,shared < prior.Length ? shared + 1 : null,change);
    }

    private static bool Same(ChatMessage a, ChatMessage b) => ReferenceEquals(a,b) ||
        a.Role == ChatRole.Tool && b.Role == ChatRole.Tool &&
        a.Contents is [FunctionResultContent x] && b.Contents is [FunctionResultContent y] &&
        x.CallId == y.CallId && Equals(x.Result,y.Result);
}

internal sealed class LayerMeter
{
    private long? _published;
    internal StreamLayer Value { get; private set; }

    // Only gaps between observations belong to MaxGapMs. First wait and
    // time since the last observation are independently recoverable.
    internal bool Add(long elapsed, int increment = 1)
    {
        var prior = Value;
        if (elapsed<0 || elapsed<prior.LastMs) return false;
        Value = new(prior.Count + increment, prior.FirstMs ?? elapsed, elapsed,
            Math.Max(prior.MaxGapMs, elapsed - (prior.LastMs ?? elapsed)));
        if (_published.HasValue && elapsed - _published.Value < 2000) return false;
        _published = elapsed;
        return true;
    }
}

// One projection per attempt. Counts are transport invocations, not provider-side work.
public sealed record ModelAttemptEvent(string SessionId, string TurnId, int Step, int Attempt, string Name,
    long LastActivityUtcMs, int? HttpAttempts = null, string? Category = null, int? DelayMs = null,
    long? Input = null, long? Output = null, long? Cached = null, long? ElapsedMs = null,
    long? FirstUpdateMs = null, int? Updates = null) : RuntimeEvent(SessionId, TurnId)
{
    public string ItemId => $"{TurnId}:stream:{Step}:{Attempt}";
    public PromptPrefix? Prefix { get; init; }
    public decimal? CacheHitPercent => Input is > 0 && Cached is >= 0 && Cached <= Input
        ? Math.Round(100m * Cached.Value / Input.Value,1,MidpointRounding.AwayFromZero) : null;
    public int? Frames { get; init; }
    public StreamLayer? Body { get; init; }
    public StreamLayer? Sse { get; init; }
    public StreamLayer? Sdk { get; init; }
    public StreamLayer? Consumed { get; init; }
    public StreamLayer? Text { get; init; }
    public StreamLayer? ArgumentDeltas { get; init; }
    // Monotonic offsets from this attempt. Later execution observations are
    // annotations, never added to the duration of the model request.
    public long? SentMs { get; init; }
    public long? ArgumentsMs { get; init; }
    public long? ExecutableMs { get; init; }
    public long? PublishedMs { get; init; }
    public long? DispatchMs { get; init; }
    public long? ApprovalStartMs { get; init; }
    public long? ApprovalEndMs { get; init; }
    public long? ToolEndMs { get; init; }
    public long? FinishMs { get; init; }
    public long? TextTailMs => Text?.LastMs is long last && ElapsedMs>=last ? ElapsedMs-last : null;
    public bool? TextBuffered { get; init; }
    public long? SnapshotUtcMs { get; init; }
    private static string Duration(long ms) => ms < 1000 ? $"{ms} ms" : $"{ms / 1000.0:0.0} s";
    public string Summary => $"步骤 {Step} · 尝试 {Attempt} · " + (Name switch
    {
        "Streaming" when ArgumentDeltas is { Count:>0 } args && args.LastMs >= (Text?.LastMs ?? 0) => "正在接收工具参数",
        "Streaming" when Text is { Count:0 } => "已收到数据，等待模型输出",
        "Streaming" when TextBuffered == true => "已收到正文，等待核验",
        "Streaming" => "正在接收模型输出",
        "Retry" => $"等待重试 {DelayMs} ms · {Category}",
        "Interrupted" => $"流中断 · {Category} · 退避 {DelayMs} ms",
        "Exhausted" => $"重试耗尽 · {Category}",
        "Failed" => $"请求失败 · {Category}",
        "Cancelled" => "已取消",
        "Recovered" => "重试已恢复",
        "Completed" => "响应已接收",
        _ => "等待模型响应"
    }) + (ElapsedMs is > 0 ? " · " + Duration(ElapsedMs.Value) : "") +
        (Output.HasValue ? $" · 输出 {Output} tok" : Updates is > 0 ? $" · {Updates} 次更新" : "") +
        (CacheHitPercent is { } rate ? FormattableString.Invariant($" · 缓存命中 {rate:F1}%") : "") +
        (Frames is > 0 ? $" · {Frames} 帧" : "") +
        (Body is { } body ? $" · 已读 {body.Count} B" : "") +
        (FirstUpdateMs.HasValue && Name != "Streaming" ? " · 首次更新 " + Duration(FirstUpdateMs.Value) : "");
}

// Enrich the existing Item after dispatch without reporting a second completed request.
public sealed record AttemptDetailEvent(ModelAttemptEvent Snapshot) : RuntimeEvent(Snapshot.SessionId,Snapshot.TurnId);

internal sealed class AttemptCounter : IDisposable
{
    private static readonly AsyncLocal<AttemptCounter?> Active = new();
    private readonly AttemptCounter? _prior = Active.Value;
    private int _count;
    internal AttemptCounter() => Active.Value = this;
    internal int? Count => _count == 0 ? null : _count;
    internal Action? OnSend { get; set; }
    internal Func<long>? Elapsed { get; set; }
    internal long? FirstCompleteArguments { get; set; }
    internal Action? OnFrame { get; set; }
    internal Action<int>? OnRead { get; set; }
    internal Action? OnSdk { get; set; }
    internal Action? OnArgumentDelta { get; set; }
    internal static AttemptCounter? Current => Active.Value;
    public void Dispose()
    {
        OnSend=null;
        Elapsed=null;
        OnFrame = null;
        OnRead = null;
        OnSdk = null;
        OnArgumentDelta = null;
        Active.Value = _prior;
    }

    internal sealed class TransportPolicy : PipelinePolicy
    {
        private static void Increment()
        {
            if (Active.Value is { } counter && Interlocked.Increment(ref counter._count)==1) counter.OnSend?.Invoke();
        }

        public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            Increment();
            ProcessNext(message, pipeline, currentIndex);
        }

        public override ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            Increment();
            return ProcessNextAsync(message, pipeline, currentIndex);
        }
    }
}
