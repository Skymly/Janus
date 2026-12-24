using System.ClientModel.Primitives;

namespace Janus.Runtime;

public readonly record struct StreamLayer(long Count, long? FirstMs, long? LastMs, long MaxGapMs);

internal sealed class LayerMeter
{
    private long? _published;
    internal StreamLayer Value { get; private set; }

    // Only gaps between observations belong to MaxGapMs. First wait and
    // time since the last observation are independently recoverable.
    internal bool Add(long elapsed, int increment = 1)
    {
        var prior = Value;
        Value = new(prior.Count + increment, prior.FirstMs ?? elapsed, elapsed,
            Math.Max(prior.MaxGapMs, elapsed - (prior.LastMs ?? elapsed)));
        if (_published.HasValue && elapsed - _published.Value < 2000) return false;
        _published = elapsed;
        return true;
    }
}

// One projection per attempt. Counts are transport invocations, not provider-side work.
public sealed record ModelAttemptEvent(string ThreadId, string TurnId, int Step, int Attempt, string Name,
    long LastActivityUtcMs, int? HttpAttempts = null, string? Category = null, int? DelayMs = null,
    long? Input = null, long? Output = null, long? Cached = null, long? ElapsedMs = null,
    long? FirstUpdateMs = null, int? Updates = null) : RuntimeEvent(ThreadId, TurnId)
{
    public string ItemId => $"{TurnId}:stream:{Step}:{Attempt}";
    public int? Frames { get; init; }
    public StreamLayer? Body { get; init; }
    public StreamLayer? Sse { get; init; }
    public StreamLayer? Sdk { get; init; }
    public StreamLayer? Consumed { get; init; }
    public StreamLayer? Text { get; init; }
    public bool? TextBuffered { get; init; }
    public long? SnapshotUtcMs { get; init; }
    private static string Duration(long ms) => ms < 1000 ? $"{ms} ms" : $"{ms / 1000.0:0.0} s";
    public string Summary => $"步骤 {Step} · 尝试 {Attempt} · " + (Name switch
    {
        "Streaming" when Text is { Count:0 } => "已收到数据，等待正文",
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
        (Frames is > 0 ? $" · {Frames} 帧" : "") +
        (Body is { } body ? $" · 已读 {body.Count} B" : "") +
        (FirstUpdateMs.HasValue && Name != "Streaming" ? " · 首次更新 " + Duration(FirstUpdateMs.Value) : "");
}

internal sealed class AttemptCounter : IDisposable
{
    private static readonly AsyncLocal<AttemptCounter?> Active = new();
    private readonly AttemptCounter? _prior = Active.Value;
    private int _count;
    internal AttemptCounter() => Active.Value = this;
    internal int? Count => _count == 0 ? null : _count;
    internal Action? OnFrame { get; set; }
    internal Action<int>? OnRead { get; set; }
    internal Action? OnSdk { get; set; }
    internal static AttemptCounter? Current => Active.Value;
    public void Dispose()
    {
        OnFrame = null;
        OnRead = null;
        OnSdk = null;
        Active.Value = _prior;
    }

    internal sealed class TransportPolicy : PipelinePolicy
    {
        private static void Increment()
        {
            if (Active.Value is { } counter) Interlocked.Increment(ref counter._count);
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
