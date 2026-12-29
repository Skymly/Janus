using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using StreamingUpdate = OpenAI.Chat.StreamingChatCompletionUpdate;

namespace Janus.Runtime;

internal abstract class OpenAIStreamingClient(IChatClient inner, ModelSettings? bound, string? model)
    : DelegatingChatClient(inner)
{
    // The public engine constructor also accepts an SDK client built outside
    // ChatClientFactory. Apply the same guards once without guessing its route.
    private static readonly ConditionalWeakTable<IChatClient, Lazy<OpenAIStreamingClient>> Injected = new();

    internal static IChatClient Guard(IChatClient client)
    {
        if (client is OpenAIStreamingClient || client.GetService(typeof(OpenAI.Chat.ChatClient)) is not OpenAI.Chat.ChatClient ||
            client.GetService(typeof(OpenAIStreamingClient)) is OpenAIStreamingClient) return client;
        return Injected.GetValue(client, static sdk => new(() =>
        {
#pragma warning disable MEAI001 // MEAI 11 per-client policy hook for an already constructed ChatClient.
            if (sdk.GetService(typeof(OpenAIRequestPolicies)) is OpenAIRequestPolicies policies)
                policies.AddPolicy(new ModelRequestOptionsPolicy(null, null, null),
                    System.ClientModel.Primitives.PipelinePosition.BeforeTransport);
#pragma warning restore MEAI001
            return new ChatCompletionsClient(sdk, null, null, null);
        })).Value;
    }

    // A fixed client cannot follow a Session model switch. Consent must describe
    // the actual destination, including fast variants and endpoint overrides.
    internal bool Matches(ModelSettings route, string wireModel)
    {
        if (bound == null || model != wireModel || bound.ProviderId != route.ProviderId ||
            bound.IsPilot != route.IsPilot || bound.ApiKey != route.ApiKey ||
            !ChatClientFactory.SameImageEndpoint(bound.BaseUrl, route.BaseUrl)) return false;
        if (bound.Headers is not { Count: > 0 } headers) return route.Headers is not { Count: > 0 };
        return route.Headers?.Count == headers.Count &&
            route.Headers.All(h => headers.TryGetValue(h.Key, out var value) && value == h.Value);
    }

    protected static async ValueTask<bool> MoveNextAsync(IAsyncEnumerator<ChatResponseUpdate> source)
    {
        try { return await source.MoveNextAsync().ConfigureAwait(false); }
        catch (Exception ex) when (ex is ArgumentException or JsonException)
        {
            throw new IncompleteResponseException("响应格式或结束原因无效");
        }
    }
}

/// <summary>Chat Completions has a finish reason per choice. EOF and the SSE terminator
/// both end the SDK iterator, neither says that the choice completed.</summary>
internal sealed class ChatCompletionsClient(IChatClient inner, DeepSeekReplay? replay, ModelSettings? bound, string? model)
    : OpenAIStreamingClient(inner, bound, model)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var response = await InnerClient.GetResponseAsync(replay?.Prepare(messages) ?? messages, options, cancellationToken)
            .ConfigureAwait(false);
        response.RawRepresentation = null;
        foreach (var message in response.Messages)
        {
            var reasoning = replay != null ? new StringBuilder() : null;
            TakePrivateReasoning(message.Contents, reasoning);
            message.RawRepresentation = null;
            if (replay != null)
            {
                message.MessageId = Guid.NewGuid().ToString("N");
                replay.Remember(message.MessageId, reasoning!.ToString());
            }
        }
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ChatFinishReason? finish = null;
        var fragments = new Dictionary<int, Fragment>();
        var calls = new List<FunctionCallContent>();
        var reasoning = replay != null ? new StringBuilder() : null;
        var messageId = replay != null ? Guid.NewGuid().ToString("N") : null;
        var invalid = false;
        await using var source = InnerClient.GetStreamingResponseAsync(replay?.Prepare(messages) ?? messages, options, cancellationToken)
            .GetAsyncEnumerator(cancellationToken);
        while (await MoveNextAsync(source).ConfigureAwait(false))
        {
            AttemptCounter.Current?.OnSdk?.Invoke();
            var update = source.Current;
            // MEAI emits a final aggregate after parsing the SSE stream. A fragment
            // without a name can disappear entirely; compare against the SDK deltas.
            if (update.RawRepresentation is StreamingUpdate raw)
            {
                foreach (var part in raw.ToolCallUpdates)
                {
                    if (!fragments.TryGetValue(part.Index, out var fragment))
                        fragments[part.Index] = fragment = new Fragment();
                    if (fragment.Id != null && part.ToolCallId is { Length: > 0 } id && fragment.Id != id ||
                        fragment.Name != null && part.FunctionName is { Length: > 0 } name && fragment.Name != name)
                        invalid = true;
                    fragment.Id ??= part.ToolCallId;
                    fragment.Name ??= part.FunctionName;
                    if (part.FunctionArgumentsUpdate is { } data && !data.ToMemory().IsEmpty)
                    {
                        fragment.Arguments.Append(data.ToString());
                        fragment.LastPart=AttemptCounter.Current?.Elapsed?.Invoke();
                        AttemptCounter.Current?.OnArgumentDelta?.Invoke();
                    }
                }
            }
            finish ??= update.FinishReason;
            TakePrivateReasoning(update.Contents, reasoning);
            update.RawRepresentation = null;
            if (messageId != null) update.MessageId = messageId;
            if (update.Contents.Any(c => c is FunctionCallContent))
            {
                if (finish == null)
                    throw new HttpIOException(HttpRequestError.ResponseEnded, "Incomplete chat event stream.");
                // MEAI 11 aggregates by first encounter, not by declared index.
                // Reassemble the aggregate in the provider's intended order.
                var batch = update.Contents.OfType<FunctionCallContent>().ToArray();
                ModelResponseGuard.Validate(finish, batch);
                if (calls.Count != 0 || fragments.Count != batch.Length)
                    throw new IncompleteResponseException("工具分片数量不一致");
                var byId = batch.ToDictionary(c => c.CallId, StringComparer.Ordinal);
                for (int i = 0; i < batch.Length; i++)
                {
                    if (!fragments.TryGetValue(i, out var fragment) || fragment.Id == null ||
                        !byId.Remove(fragment.Id, out var call) || call.Name != fragment.Name || !fragment.ValidArguments())
                        throw new IncompleteResponseException("工具分片与解析结果不一致");
                    // Backdate only after validating the aggregate. An intermediate
                    // JSON prefix is not a dispatchable function call.
                    if (fragment.LastPart is long at && AttemptCounter.Current is { } meter)
                        meter.FirstCompleteArguments=Math.Min(at,meter.FirstCompleteArguments??at);
                    calls.Add(call);
                }
                update.Contents = [.. update.Contents.Where(c => c is not FunctionCallContent), .. calls];
            }
            invalid |= update.Contents.Any(c => c is ErrorContent);
            yield return update;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (finish is null)
            throw new HttpIOException(HttpRequestError.ResponseEnded, "Incomplete chat event stream.");
        ModelResponseGuard.Validate(finish, calls);
        if (invalid || fragments.Count != calls.Count)
            throw new IncompleteResponseException("工具分片与解析结果不一致");
        replay?.Remember(messageId!, reasoning!.ToString());
    }

    private sealed class Fragment
    {
        internal long? LastPart;
        internal string? Id, Name;
        internal readonly StringBuilder Arguments = new();

        // MEAI converts JSON to a dictionary, losing duplicate field names.
        internal bool ValidArguments()
        {
            try
            {
                using var doc = JsonDocument.Parse(Arguments.ToString(), new() { AllowDuplicateProperties = false });
                return doc.RootElement.ValueKind == JsonValueKind.Object;
            }
            catch (JsonException) { return false; }
        }
    }

    // MEAI 11 exposes the vendor's reasoning_content as TextReasoningContent.
    // Keep it in the Turn-local replay only, never in a Runtime event or ordinary history.
    private static void TakePrivateReasoning(IList<AIContent> contents, StringBuilder? reasoning)
    {
        for (int i = 0; i < contents.Count;)
        {
            if (contents[i] is TextReasoningContent thought)
            {
                reasoning?.Append(thought.Text);
                contents.RemoveAt(i);
            }
            else i++;
        }
    }
}

internal sealed class IncompleteResponseException(string detail) : Exception($"模型响应未完整结束：{detail}。");

internal static class ModelResponseGuard
{
    // Preflight the entire response before even a PreToolUse hook or approval can run.
    internal static int CheckDispatch(ChatResponse response, IReadOnlyDictionary<string, AIFunction> functions,
        VerificationLedger checks, out Dictionary<string,string> corrections)
    {
        var contents = response.Messages.SelectMany(m => m.Contents);
        var calls = contents.OfType<FunctionCallContent>().ToArray();
        Validate(response.FinishReason, calls);
        corrections = new(StringComparer.Ordinal);
        HashSet<string>? ids = null;
        if (contents.Any(c => c is ErrorContent))
            throw new IncompleteResponseException("模型拒绝了请求");

        foreach (var call in calls)
        {
            functions.TryGetValue(call.Name, out var function);
            // A complete but invalid declaration can be corrected in-band.
            // Still preflight every other call; never dispatch part of a batch.
            if (function is BehaviorFunction && call.Exception == null)
            {
                if (Acceptance.Bind(call.Arguments,ids ??= checks.BehaviorIds(),out _) is { } error)
                    corrections.Add(call.CallId,error);
                continue;
            }
            var checkedContract = function is not (null or McpFunction) && call.Exception==null &&
                call.Arguments!=null && call.Name is "RunProcess" or "RunCommand" or "RunScript" or "RunTurnFile"
                    or "RunAvaloniaCheck" or "CaptureAvalonia";
            if (checkedContract && ToolArguments.Correction(call.Name,function!.JsonSchema,
                JsonSerializer.SerializeToElement(call.Arguments,function.JsonSerializerOptions),function.JsonSerializerOptions) is { } issue)
            {
                corrections.Add(call.CallId,issue);
                continue;
            }
            // Unframed clients report unknown names and single MCP parse errors
            // as tool results without invoking a tool. Never split a parse failure.
            if (response.FinishReason is null && (calls.Length == 1 || function == null))
            {
                if (call.Exception != null && function is not McpFunction)
                    throw new IncompleteResponseException("工具参数解析失败");
                continue;
            }

            if (function == null)
                throw new IncompleteResponseException("请求了不可用的工具");
            var args = call.Arguments!;
            var schema = function.JsonSchema;
            if (!checkedContract && !ToolArguments.Matches(schema, JsonSerializer.SerializeToElement(args, function.JsonSerializerOptions)))
                throw new IncompleteResponseException("工具参数与声明的结构不符");

            // MEAI parses a JSON object first; converting each parameter normally
            // waits until InvokeAsync. Check the same CLR types before dispatch.
            if (function.UnderlyingMethod is not { } method) continue;
            foreach (var parameter in method.GetParameters())
            {
                if (!args.TryGetValue(parameter.Name!, out var value)) continue;
                if (value == null && !parameter.IsOptional)
                    throw new IncompleteResponseException("必要的工具参数为空");
                if (value is not JsonElement element) continue;
                try
                {
                    var bound = element.Deserialize(parameter.ParameterType, function.JsonSerializerOptions);
                    if (bound is FileEditReplacement[] edits && (edits.Length == 0 ||
                        edits.Any(e => e == null || string.IsNullOrEmpty(e.OldText) || e.NewText == null)))
                        throw new IncompleteResponseException("缺少批量编辑参数");
                }
                catch (JsonException) { throw new IncompleteResponseException("工具参数格式无效"); }
            }
        }
        return calls.Length;
    }

    internal static void Validate(ChatFinishReason? finish, IReadOnlyList<FunctionCallContent> calls)
    {
        // Other IChatClient implementations need not implement Chat Completions'
        // framing. When a reason is provided its semantics still apply.
        if (finish == ChatFinishReason.Length) throw new IncompleteResponseException("达到输出长度上限");
        if (finish == ChatFinishReason.ContentFilter) throw new IncompleteResponseException("内容被过滤");
        if (finish != null && finish != (calls.Count == 0 ? ChatFinishReason.Stop : ChatFinishReason.ToolCalls))
            throw new IncompleteResponseException("结束原因与工具批次不一致");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var call in calls)
        {
            if (string.IsNullOrWhiteSpace(call.CallId) || string.IsNullOrWhiteSpace(call.Name) || !ids.Add(call.CallId) ||
                (finish != null || calls.Count > 1) && (call.Exception != null || call.Arguments == null))
                throw new IncompleteResponseException("工具批次或参数不完整");
        }
    }
}
