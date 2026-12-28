using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Janus.Protocols.Worker;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Worker;

internal sealed class RemoteCapabilities(Turn turn, int childLimit) : ICustomizationAccess, IWorkspaceCoordinator, ISubagentOrchestrator
{
    public KnowledgeDocument LoadSkill(string id) => turn.Call<KnowledgeDocument>("Skill", id);
    public KnowledgeDocument ReadSkillResource(string id, string path) => turn.Call<KnowledgeDocument>("Resource", new { id, path });
    public KnowledgeDocument ReadMemory(string id) => turn.Call<KnowledgeDocument>("Memory", id);
    public IReadOnlyList<MemoryMatch> SearchMemory(string query, string scope) => turn.Call<MemoryMatch[]>("Search", new { query, scope });
    public IReadOnlyList<KnowledgeDocument> PathRules(string path) => turn.Call<KnowledgeDocument[]>("Rules", path);
    public MemoryWriteResult WriteMemory(string scope, string name, string text, string? version, CancellationToken token) =>
        turn.CallAsync<MemoryWriteResult>("WriteMemory", new { scope, name, text, version }, token).GetAwaiter().GetResult();

    public async ValueTask<IDisposable> AcquireAsync(string path, CancellationToken token) =>
        new Lease(turn, await turn.CallAsync<long>("Lease", path, token));
    public async Task<IDisposable?> ReserveAsync(string root, CancellationToken token) =>
        new Lease(turn, await turn.CallAsync<long>("Reserve", root, token));
    public IWorkspaceScan? TryScan(string root, VerificationInputs? pass = null) =>
        turn.Call<long>("Scan", root) is > 0 and var id ? new Lease(turn, id) : null;

    private sealed class Lease(Turn turn, long id) : IWorkspaceScan
    {
        private long _handle = id;
        public bool ReuseCache => false;
        public bool Interrupted => turn.Stop.IsCancellationRequested;
        public bool Finish()
        {
            var handle = Interlocked.Exchange(ref _handle, 0);
            return handle > 0 && turn.CallAsync<bool>("Release", handle).GetAwaiter().GetResult();
        }
        public void Dispose() => Finish();
    }

    public int MaxConcurrency => childLimit;
    public async Task<SubagentStatus> SpawnAsync(SubagentSpec spec, CancellationToken token) =>
        (await SpawnBatchAsync([spec], token)).Single();
    public async Task<IReadOnlyList<SubagentStatus>> SpawnBatchAsync(IReadOnlyList<SubagentSpec> specs, CancellationToken token) =>
        await turn.CallAsync<SubagentStatus[]>("Spawn", specs, token);
    public async Task<IReadOnlyList<SubagentStatus>> ListAsync(CancellationToken token) =>
        await turn.CallAsync<SubagentStatus[]>("Children", true, token);
    public Task<SubagentStatus> SteerAsync(string id, string message, CancellationToken token) =>
        turn.CallAsync<SubagentStatus>("ChildSteer", new { id, message }, token);
    public Task CancelAsync(string id, CancellationToken token) => turn.CallAsync<bool>("ChildCancel", id, token);
    public async Task<IReadOnlyList<SubagentStatus>> WaitAsync(IReadOnlyList<string> ids, int? timeout, CancellationToken token) =>
        (await WaitBatchAsync(ids, timeout, true, token)).Results;
    public Task<SubagentBatchSummary> WaitBatchAsync(IReadOnlyList<string>? ids, int? timeout, bool all, CancellationToken token) =>
        turn.CallAsync<SubagentBatchSummary>("ChildWait", new { ids, timeout, all }, token);
}

internal sealed class RemoteMcp(Turn turn, string server, int handle) : IMcpClient
{
    public string ServerName => server;
    public async Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken token) =>
        (await turn.CallAsync<ToolSchema[]>("McpList", new { handle }, token))
            .Select(t => new McpTool(t.Name, t.Description, t.Schema)).ToArray();
    public async Task<McpToolResult> CallToolAsync(string name, JsonElement arguments, CancellationToken token) =>
        new(await turn.CallAsync<JsonElement>("McpCall", new { handle, name, arguments }, token));
    public async Task<string> CallAsync(string name, JsonElement arguments, CancellationToken token) =>
        (await CallToolAsync(name, arguments, token)).TextOrThrow();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class RemoteModel(Turn turn, string route) : IChatClient
{
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken);
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var tools = options?.Tools?.OfType<AIFunction>().Select(t => new ToolSchema(t.Name, t.Description, t.JsonSchema)).ToArray();
        string? Property(string key) => options?.AdditionalProperties?.TryGetValue(key, out var value) == true ? value as string : null;
        var request = new ModelCall(route, messages.ToArray(), options?.Instructions, options?.MaxOutputTokens, tools ?? [],
            options?.Reasoning, Property("reasoning_effort"), Property("service_tier"));
        var updates = Channel.CreateBounded<ChatResponseUpdate>(128);
        var response = turn.CallAsync<bool>("Model", request, cancellationToken, updates);
        await foreach (var update in updates.Reader.ReadAllAsync(cancellationToken)) yield return update;
        await response;
    }
}
