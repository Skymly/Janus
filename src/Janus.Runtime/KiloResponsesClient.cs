using System.ClientModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Responses;

namespace Janus.Runtime;

#pragma warning disable OPENAI001 // OpenAI 2.15 marks the typed Responses API experimental.
/// <summary>Kilo's ChatGPT connection accepts stateless Responses requests only.</summary>
internal sealed class KiloResponsesClient(OpenAIClient sdk, ModelSettings route, string model, string? effort, string? tier)
    : OpenAIStreamingClient(sdk.GetResponsesClient().AsIChatClient(model), route, model)
{
    internal static bool Supports(Uri? endpoint, string model) =>
        KiloGateway.IsEndpoint(endpoint)
        && (model.StartsWith("openai/gpt-5", StringComparison.Ordinal) ||
            model.StartsWith("openai/gpt-6", StringComparison.Ordinal));

    // Use the same guarded stream for auxiliary requests such as compaction and approval.
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken);

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var request = options?.Clone() ?? new ChatOptions();
        request.ConversationId = null;
        request.RawRepresentationFactory = _ => new CreateResponseOptions
        {
            StoredOutputEnabled = false,
            ReasoningOptions = effort == null ? null : new() { ReasoningEffortLevel = new(effort) },
            ServiceTier = tier == null ? (ResponseServiceTier?)null : new ResponseServiceTier(tier)
        };

        // MEAI emits a function at output_item.done, before the response as a whole
        // has succeeded. Only release a batch matching the final output snapshot.
        var pending = new Dictionary<int, PendingCall>();
        var completed = false;
        string? responseId = null;
        await using var source = InnerClient.GetStreamingResponseAsync(messages, request, cancellationToken)
            .GetAsyncEnumerator(cancellationToken);
        async ValueTask<bool> MoveNextResponseAsync()
        {
            try { return await MoveNextAsync(source).ConfigureAwait(false); }
            catch (ClientResultException ex) when (ex.Status is 401 or 403 &&
                ex.GetRawResponse()?.Content is { } body && KiloGateway.Rejection(ex.Status, body.ToMemory()) is { } rejection)
            {
                throw rejection;
            }
        }
        while (await MoveNextResponseAsync().ConfigureAwait(false))
        {
            var update = source.Current;
            var meter = AttemptCounter.Current;
            meter?.OnSdk?.Invoke();
            if (completed || update.Contents.Any(c => c is ErrorContent))
                throw new IncompleteResponseException("响应包含错误或多余事件");

            // Keep private reasoning and unconfirmed calls out of ordinary history.
            if (update.Contents.Any(c => c is TextReasoningContent))
                update.Contents = [.. update.Contents.Where(c => c is not TextReasoningContent)];
            switch (update.RawRepresentation)
            {
                case StreamingResponseCreatedUpdate created:
                    if (responseId != null) throw new IncompleteResponseException("重复的响应开始事件");
                    responseId = created.Response.Id;
                    break;
                case StreamingResponseErrorUpdate or StreamingResponseFailedUpdate or StreamingResponseIncompleteUpdate:
                    throw new IncompleteResponseException("模型未成功完成响应");
                case StreamingResponseRefusalDeltaUpdate or StreamingResponseRefusalDoneUpdate:
                    throw new IncompleteResponseException("模型拒绝了请求");
                case StreamingResponseOutputItemAddedUpdate { Item: FunctionCallResponseItem start } added:
                    if (!pending.TryAdd(added.OutputIndex, new PendingCall(start)))
                        throw new IncompleteResponseException("重复的工具调用");
                    break;
                case StreamingResponseFunctionCallArgumentsDeltaUpdate delta:
                    if (!pending.TryGetValue(delta.OutputIndex, out var target) || target.ItemId != delta.ItemId)
                        throw new IncompleteResponseException("工具参数缺少对应的调用");
                    meter?.OnArgumentDelta?.Invoke();
                    break;
                case StreamingResponseOutputItemDoneUpdate { Item: FunctionCallResponseItem item } done:
                    if (!pending.TryGetValue(done.OutputIndex, out var entry) ||
                        update.Contents.OfType<FunctionCallContent>().ToArray() is not [var call])
                        throw new IncompleteResponseException("工具调用与解析结果不一致");
                    entry.Finish(item, call);
                    update.Contents = [.. update.Contents.Where(c => c is not FunctionCallContent)];
                    if (meter != null) meter.FirstCompleteArguments ??= meter.Elapsed?.Invoke();
                    break;
                case StreamingResponseCompletedUpdate end:
                    if (end.Response.Status != ResponseStatus.Completed || end.Response.Error != null ||
                        responseId != null && responseId != end.Response.Id)
                        throw new IncompleteResponseException("响应状态或标识不一致");
                    var calls = new List<FunctionCallContent>();
                    for (var i = 0; i < end.Response.OutputItems.Count; i++)
                    {
                        if (end.Response.OutputItems[i] is not FunctionCallResponseItem final) continue;
                        if (!pending.Remove(i, out var match))
                            throw new IncompleteResponseException("最终响应包含未知的工具调用");
                        calls.Add(match.Validate(final));
                    }
                    if (pending.Count != 0) throw new IncompleteResponseException("最终响应缺少工具调用");
                    ModelResponseGuard.Validate(update.FinishReason, calls);
                    if (calls.Count != 0) update.Contents = [.. update.Contents, .. calls];
                    completed = true;
                    break;
            }

            update.RawRepresentation = null;
            yield return update;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!completed)
            throw new HttpIOException(HttpRequestError.ResponseEnded, "Incomplete Responses event stream.");
    }

    private sealed class PendingCall(FunctionCallResponseItem start)
    {
        internal string ItemId => start.Id;
        private FunctionCallContent? _call;
        private BinaryData? _arguments;

        private bool Matches(FunctionCallResponseItem item) =>
            item.Id == start.Id && item.CallId == start.CallId && item.FunctionName == start.FunctionName &&
            item.Status is null or FunctionCallStatus.Completed;

        internal void Finish(FunctionCallResponseItem item, FunctionCallContent call)
        {
            if (_call != null || !Matches(item) || call.CallId != item.CallId || call.Name != item.FunctionName)
                throw new IncompleteResponseException("工具调用与开始事件不一致");
            _call = call;
            _arguments = item.FunctionArguments;
        }

        internal FunctionCallContent Validate(FunctionCallResponseItem final)
        {
            if (_call == null || !Matches(final) || _arguments == null || final.FunctionArguments == null ||
                !_arguments.ToMemory().Span.SequenceEqual(final.FunctionArguments.ToMemory().Span))
                throw new IncompleteResponseException("工具调用与最终响应不一致");
            try
            {
                using var doc = JsonDocument.Parse(final.FunctionArguments.ToMemory(), new() { AllowDuplicateProperties = false });
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    throw new IncompleteResponseException("工具参数必须为对象");
            }
            catch (JsonException) { throw new IncompleteResponseException("工具参数格式无效"); }
            return _call;
        }
    }
}
#pragma warning restore OPENAI001
