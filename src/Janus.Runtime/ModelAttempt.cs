using System.ClientModel.Primitives;

namespace Janus.Runtime;

// One projection per attempt. Counts are transport invocations, not provider-side work.
public sealed record ModelAttemptEvent(string ThreadId, string TurnId, int Step, int Attempt, string Name,
    long LastActivityUtcMs, int? HttpAttempts = null, string? Category = null, int? DelayMs = null,
    long? Input = null, long? Output = null, long? Cached = null, long? ElapsedMs = null,
    long? FirstUpdateMs = null, int? Updates = null) : RuntimeEvent(ThreadId, TurnId)
{
    public string ItemId => $"{TurnId}:stream:{Step}:{Attempt}";
    public int? Frames { get; init; }
    private static string Duration(long ms) => ms < 1000 ? $"{ms} ms" : $"{ms / 1000.0:0.0} s";
    public string Summary => $"步骤 {Step} · 尝试 {Attempt} · " + (Name switch
    {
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
    internal static void FrameReceived() => Active.Value?.OnFrame?.Invoke();
    public void Dispose()
    {
        OnFrame = null;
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
