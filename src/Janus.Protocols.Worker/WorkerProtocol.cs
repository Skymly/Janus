using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Protocols.Worker;

internal sealed record ExecutionIdentity(string SessionId, string TurnId, long Epoch);
internal sealed record WorkspaceReference(string Id, string LocalRoot);
internal sealed record SessionStart(int Version, ExecutionIdentity Identity, WorkspaceReference Workspace,
    string UserText, string Mode, WorkModeDescriptor? WorkMode, ApprovalPolicyKind ApprovalPolicy,
    bool ForceCompact, int SubagentDepth, string[]? AllowedWritePaths, StaticRulesSnapshot Rules)
{
    internal static SessionStart From(TurnRequest request, long epoch) => new(1,
        new(request.SessionId, request.TurnId, epoch), new(request.SessionId, Path.GetFullPath(request.Workspace)),
        request.UserText, request.Mode.Name, request.WorkMode, request.ApprovalPolicy, request.ForceCompact,
        request.SubagentDepth, request.AllowedWritePaths?.ToArray(), request.Rules);
}

// Explicit allowlist: neither TurnRequest nor ModelSettings is a wire contract.
internal sealed record Launch(SessionStart Start, bool Scripted, string? TraceParent, HistoryItem[] History,
    TurnContextRetention Retention, string? Model, string? Provider, ModelOptions? Options, ModelCapabilities? Capabilities,
    string? Variant, ImagePrompt.Part[]? Images, string? Vision, bool CanCompact, bool CanJudge, bool CanAudit,
    string[] Servers, string? Index, string? Skill, int ChildLimit, PlanStepState[]? Tasks,
    string? TaskTitle, string[]? Retired, HookDescriptor[] Hooks, int CheckCount = 0, bool UsesResponses = false,
    VisionSelection VisionMode = VisionSelection.FollowCurrent, int VisionMaxOutputTokens = 16);
internal sealed record HookDescriptor(string Id, string Name, HookStage Stage, string? Tool, int? Timeout, int? Output, bool HighRisk);
internal sealed record HookCall(int Handle, byte[] Input, int Timeout, int Output);
internal sealed record Steer(string Id, string Text);
internal sealed record Decision(string Id, ApprovalDecision Value);
internal sealed record Sample(int Pid, long PrivateBytes, long CpuMs);
internal sealed record ToolSchema(string Name, string Description, JsonElement Schema);
internal sealed record ModelCall(string Route, ChatMessage[] Messages, string? Instructions, int? MaxTokens,
    ToolSchema[] Tools, ReasoningOptions? Reasoning, string? Effort, string? Tier);
// Only a closed category and numeric status cross the pipe. Provider messages may contain credentials.
internal enum ModelFailureKind { Permanent, Http, Timeout, Transport, Incomplete, KiloRejection }
internal sealed record ModelFailure(ModelFailureKind Kind, int? Status = null);
internal sealed record Frame(int Version, Guid WorkerId, long Epoch, string Method, long Id, JsonElement Data)
{
    internal T Read<T>() => Data.Deserialize<T>(WorkerPipe.Json) ?? throw new InvalidDataException();
}

internal sealed class WorkerPipe(Stream input, Stream output)
{
    internal const int MaxFrame = 16 * 1024 * 1024;
    private readonly SemaphoreSlim _writer = new(1);
    internal static readonly JsonSerializerOptions Json = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { Polymorphism } },
        MaxDepth = 64
    };

    private static void Polymorphism(JsonTypeInfo info)
    {
        if (info.Type != typeof(RuntimeEvent) && info.Type != typeof(HistoryItem)) return;
        var options = new JsonPolymorphismOptions();
        foreach (var type in info.Type.Assembly.GetTypes().Where(t => t.IsSealed && t.BaseType == info.Type))
            options.DerivedTypes.Add(new JsonDerivedType(type, type.Name));
        info.PolymorphismOptions = options;
    }

    internal async Task SendAsync<T>(Guid worker, long epoch, string method, T data, long id = 0, CancellationToken token = default)
    {
        await _writer.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new
                { Version = 1, WorkerId = worker, Epoch = epoch, Method = method, Id = id, Data = data }, Json);
            if (bytes.Length > MaxFrame) throw new InvalidDataException("Worker frame too large.");
            var header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
            // Once the header is written, cancellation must close the pipe, never splice two frames.
            await output.WriteAsync(header).ConfigureAwait(false);
            await output.WriteAsync(bytes).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
        }
        finally { _writer.Release(); }
    }

    internal async Task<Frame> ReadAsync(CancellationToken token = default)
    {
        var header = new byte[4];
        await input.ReadExactlyAsync(header, token).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxFrame) throw new InvalidDataException("Invalid Worker frame size.");
        var bytes = new byte[length];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<Frame>(bytes, Json) is { Version: 1 } frame
            ? frame : throw new InvalidDataException("Worker protocol mismatch.");
    }
}
