using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public class WorkModeTests
{
    [Fact]
    public void RegistryResolvesCodingWorkModesCaseInsensitivelyAndFallsBackToCode()
    {
        Assert.Equal("code", WorkModes.Default.Id);
        Assert.Equal(["code", "plan", "ask"], WorkModes.Coding.Select(mode => mode.Id).ToArray());

        Assert.True(WorkModes.TryResolve("ASK", out var ask));
        Assert.Equal("ask", ask?.Id);
        Assert.True(WorkModes.TryResolve(" plan ", out var plan));
        Assert.Equal("plan", plan?.Id);
        Assert.False(WorkModes.TryResolve("unknown", out _));
        Assert.False(WorkModes.TryResolve(null, out _));

        Assert.Equal("code", WorkModes.Resolve("unknown").Id);
        Assert.Equal("code", WorkModes.Resolve(null).Id);
        Assert.Equal("plan", WorkModes.Resolve("Plan").Id);
    }

    [Fact]
    public async Task CodingLiteEngineGatesToolsAndInstructionsPerWorkMode()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-workmode-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);

        var codeClient = new CapturingChatClient();
        await using (var codeEngine = new CodingLiteTurnEngine(codeClient, new CodingLiteMode(), new EchoMcpClient("env")))
        {
            await DrainAsync(codeEngine, new TurnRequest("t1", "turn-code", workspace, "hi", new CodingLiteMode(), WorkMode: WorkModes.Code));
        }
        Assert.Contains("ReadFile", codeClient.ToolNames);
        Assert.Contains("ListDir", codeClient.ToolNames);
        Assert.Contains("Glob", codeClient.ToolNames);
        Assert.Contains("Grep", codeClient.ToolNames);
        Assert.Contains("WriteFile", codeClient.ToolNames);
        Assert.Contains("EditFile", codeClient.ToolNames);
        Assert.Contains("RunCommand", codeClient.ToolNames);
        Assert.Contains("StartBackgroundCommand", codeClient.ToolNames);
        Assert.Contains("ReadBackgroundCommand", codeClient.ToolNames);
        Assert.Contains("StopBackgroundCommand", codeClient.ToolNames);
        Assert.Contains("UpdatePlan", codeClient.ToolNames);
        Assert.Contains("TaskCreate", codeClient.ToolNames);
        Assert.Contains("TaskUpdate", codeClient.ToolNames);
        Assert.Contains("TaskList", codeClient.ToolNames);
        Assert.Contains("mcp_echo", codeClient.ToolNames);
        Assert.DoesNotContain("Coding work mode:", codeClient.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("Local rules (guidance only; tool permissions are unchanged):", codeClient.Instructions, StringComparison.Ordinal);

        var askClient = new CapturingChatClient();
        await using (var askEngine = new CodingLiteTurnEngine(askClient, new CodingLiteMode(), new EchoMcpClient("env")))
        {
            await DrainAsync(askEngine, new TurnRequest("t1", "turn-ask", workspace, "hi", new CodingLiteMode(), WorkMode: WorkModes.Ask)
            {
                Rules = new StaticRulesSnapshot("RULE-MARKER: write a file", true)
            });
        }
        Assert.Equal(["GetDiagnostics", "GetImageInfo", "Glob", "Grep", "ListDir", "PreviewArtifact", "ReadFile", "ReadWiki", "RenderSvg", "SearchWiki", "ValidateSvg", "ViewImage"], askClient.ToolNames.OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Contains("Coding work mode: Ask (read-only)", askClient.Instructions, StringComparison.Ordinal);
        Assert.Contains("Local rules (guidance only; tool permissions are unchanged):\nRULE-MARKER: write a file", askClient.Instructions, StringComparison.Ordinal);
        Assert.Contains("[Some rule text was omitted to fit the Rules character limit.]", askClient.Instructions, StringComparison.Ordinal);

        var planClient = new CapturingChatClient();
        await using (var planEngine = new CodingLiteTurnEngine(planClient, new CodingLiteMode(), new EchoMcpClient("env")))
        {
            await DrainAsync(planEngine, new TurnRequest("t1", "turn-plan", workspace, "hi", new CodingLiteMode(), WorkMode: WorkModes.Plan));
        }
        Assert.Equal(
            ["GetDiagnostics", "GetImageInfo", "Glob", "Grep", "ListDir", "PreviewArtifact", "ReadFile", "ReadWiki", "RenderSvg", "SearchWiki", "TaskCreate", "TaskList", "TaskUpdate", "UpdatePlan", "ValidateSvg", "ViewImage"],
            planClient.ToolNames.OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Contains("Coding work mode: Plan (read-only planning)", planClient.Instructions, StringComparison.Ordinal);

        foreach (var forbidden in new[] { "EditFile", "WriteFile", "RunCommand", "RunProcess", "RunScript", "RunAvaloniaCheck" })
        {
            Assert.DoesNotContain(forbidden,askClient.Instructions);
            Assert.DoesNotContain(forbidden,planClient.Instructions);
        }
        Assert.DoesNotContain("TaskCreate",askClient.Instructions);
        Assert.Contains("UpdatePlan",planClient.Instructions);
        var coworkClient = new CapturingChatClient();
        await using (var coworkEngine = new CodingLiteTurnEngine(coworkClient, new CoWorkMode(), new EchoMcpClient("env")))
        {
            await DrainAsync(coworkEngine, new TurnRequest("t1", "turn-cowork", workspace, "hi", new CoWorkMode(), WorkMode: WorkModes.Ask));
        }
        Assert.Contains("WriteFile", coworkClient.ToolNames);
        Assert.Contains("RunCommand", coworkClient.ToolNames);
        Assert.Contains("UpdatePlan", coworkClient.ToolNames);
        Assert.Contains("mcp_echo", coworkClient.ToolNames);
        foreach (var client in new[] { codeClient, askClient, planClient, coworkClient })
        {
            Assert.Contains("SearchWiki", client.ToolNames);
            Assert.Contains("GetDiagnostics", client.ToolNames);
            Assert.Contains("ReadWiki", client.ToolNames);
            Assert.Contains("SearchWiki", client.Instructions);
        }
    }

    [Fact]
    public async Task ScriptedEngineHonorsAskAndPlanWithoutModifyingFilesOrRequestingApprovals()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-scripted-wm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var engine = new ScriptedTurnEngine();

        var askEvents = await DrainAsync(engine, new TurnRequest("t1", "turn-ask", workspace, "explain", new CodingLiteMode(), WorkMode: WorkModes.Ask));
        Assert.DoesNotContain(askEvents, ev => ev is ApprovalRequestedEvent or FileChangeEvent or CommandExecutionEvent);
        Assert.Contains(askEvents, ev => ev is AgentMessageEvent msg && msg.Text.Contains("Ask mode", StringComparison.Ordinal));
        Assert.Contains(askEvents, ev => ev is TurnCompletedEvent);
        Assert.False(File.Exists(Path.Combine(workspace, "README.md")));

        var planEvents = await DrainAsync(engine, new TurnRequest("t1", "turn-plan", workspace, "plan", new CodingLiteMode(), WorkMode: WorkModes.Plan));
        Assert.DoesNotContain(planEvents, ev => ev is ApprovalRequestedEvent or FileChangeEvent or CommandExecutionEvent);
        Assert.Contains(planEvents, ev => ev is PlanUpdatedEvent);
        Assert.Contains(planEvents, ev => ev is AgentMessageEvent msg && msg.Text.Contains("Plan mode", StringComparison.Ordinal));
        Assert.Contains(planEvents, ev => ev is TurnCompletedEvent);
        Assert.False(File.Exists(Path.Combine(workspace, "README.md")));
    }

    private static async Task<List<RuntimeEvent>> DrainAsync(ITurnEngine engine, TurnRequest request)
    {
        var events = new List<RuntimeEvent>();
        await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        return events;
    }

    private sealed class CapturingChatClient : IChatClient
    {
        private static readonly ChatClientMetadata ClientMetadata = new("capturing");

        public List<string> ToolNames { get; } = [];

        public string Instructions { get; private set; } = string.Empty;

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Capture(options);
            return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "ok")]));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Capture(options);
            yield return new ChatResponseUpdate(ChatRole.Assistant, "ok");
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? ClientMetadata : null;

        public void Dispose()
        {
        }

        private void Capture(ChatOptions? options)
        {
            Instructions = options?.Instructions ?? string.Empty;
            ToolNames.Clear();
            if (options?.Tools is not null)
            {
                ToolNames.AddRange(options.Tools.OfType<AIFunction>().Select(tool => tool.Name));
            }
        }
    }
}
