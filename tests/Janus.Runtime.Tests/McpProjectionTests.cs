using System.Text.Json;
using System.Text.Json.Nodes;

namespace Janus.Runtime.Tests;

public class McpProjectionTests
{
    [Fact]
    public async Task NestedCredentialsAreHiddenFromApprovalsAndHistoryButReachServer()
    {
        var arguments = JsonSerializer.Deserialize<JsonElement>("""{"payload":[{"api-key":"S1","safe":"ok"},{"access_token":"S2","inner":{"Cookie":"S3"}}],"flag":true}""");
        var client = new ProjectionClient();
        var judge = new CaptureJudge();
        var request = new TurnRequest("t", "turn", "", "task", new CodingLiteMode(), ApprovalPolicy: ApprovalPolicyKind.Assist);
        var events = new List<RuntimeEvent>();
        var tools = new WorkspaceTools(request, new ApprovalGate(), ev => { events.Add(ev); return Task.CompletedTask; },
            CancellationToken.None, [client], judge: judge);

        var output = await tools.CallMcpAsync("test", "echo", arguments);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(arguments.GetRawText()), JsonNode.Parse(client.Received)));
        Assert.Equal(arguments.GetRawText(), output);
        var history = Assert.Single(events.OfType<ToolCallEvent>());
        foreach (var projected in new[] { judge.Arguments!, history.Arguments })
        {
            Assert.DoesNotContain("S1", projected);
            Assert.DoesNotContain("S2", projected);
            Assert.DoesNotContain("S3", projected);
            Assert.Contains("[redacted]", projected);
            Assert.NotNull(JsonNode.Parse(projected));
        }
        Assert.Equal("[redacted]", history.Output);

        var failed = await tools.CallMcpAsync("test", "fail", arguments);
        Assert.DoesNotContain("S1", failed);
        Assert.True(JsonNode.Parse(failed)!["isError"]!.GetValue<bool>());
        var failure = events.OfType<ToolCallEvent>().Last();
        Assert.Equal(CommandExecutionStatus.Failed, failure.Status);
        Assert.DoesNotContain("S1", failure.Output);
    }

    [Fact]
    public async Task JsonResultsAndErrorsAreRedactedWithoutSensitiveArguments()
    {
        var client = new ProjectionClient();
        var approvals = new ApprovalGate();
        approvals.Grant("t", ApprovalKind.McpTool);
        var events = new List<RuntimeEvent>();
        var tools = new WorkspaceTools(new TurnRequest("t", "turn", "", "task", new CodingLiteMode()), approvals,
            ev => { events.Add(ev); return Task.CompletedTask; }, CancellationToken.None, [client]);
        var payload = JsonSerializer.SerializeToElement(new { text = "ordinary" });
        Assert.Equal("""{"token":"S4","token":"S5","nested":[{"private_key":"S6"}]}""",
            await tools.CallMcpAsync("test", "json", payload));
        var output = Assert.Single(events.OfType<ToolCallEvent>()).Output;
        using var json = JsonDocument.Parse(output);
        Assert.Equal(2, json.RootElement.EnumerateObject().Count(property => property.Name == "token"));
        Assert.DoesNotContain("S4", output);
        Assert.DoesNotContain("S5", output);
        Assert.DoesNotContain("S6", output);
        Assert.Equal("ordinary", events.OfType<ToolCallEvent>().Single().Arguments);
        var error = await tools.CallMcpAsync("test", "json-error", payload);
        Assert.DoesNotContain("S4", error);
        Assert.DoesNotContain("S4", events.OfType<ToolCallEvent>().Last().Output);
    }

    [Fact]
    public async Task OpaqueResultsAndErrorsAreWithheldFromHistoryForSensitiveInput()
    {
        var client = new ProjectionClient();
        var approvals = new ApprovalGate();
        approvals.Grant("t", ApprovalKind.McpTool);
        var events = new List<RuntimeEvent>();
        var tools = new WorkspaceTools(new TurnRequest("t", "turn", "", "task", new CodingLiteMode()), approvals,
            ev => { events.Add(ev); return Task.CompletedTask; }, CancellationToken.None, [client]);
        var payload = JsonSerializer.SerializeToElement(new { token = "S1" });
        Assert.Equal("echo S1", await tools.CallMcpAsync("test", "opaque", payload));
        Assert.Equal("[redacted]", Assert.Single(events.OfType<ToolCallEvent>()).Output);
        var error = await tools.CallMcpAsync("test", "fail", payload);
        Assert.Equal("MCP tool failed; details withheld.", JsonNode.Parse(error)!["message"]!.GetValue<string>());
        Assert.Equal("[redacted]", events.OfType<ToolCallEvent>().Last().Output);
        error = await tools.CallMcpAsync("test", "json-error", payload);
        Assert.Equal("MCP tool failed; details withheld.", JsonNode.Parse(error)!["message"]!.GetValue<string>());
        Assert.Equal("[redacted]", events.OfType<ToolCallEvent>().Last().Output);
    }

    [Theory]
    [InlineData("moved")]
    [InlineData("array")]
    public async Task JsonResultsAreWithheldWhenServerMovesInputSecrets(string name)
    {
        var client = new ProjectionClient();
        var approvals = new ApprovalGate();
        approvals.Grant("t", ApprovalKind.McpTool);
        var events = new List<RuntimeEvent>();
        var tools = new WorkspaceTools(new TurnRequest("t", "turn", "", "task", new CodingLiteMode()), approvals,
            ev => { events.Add(ev); return Task.CompletedTask; }, CancellationToken.None, [client]);
        var payload = JsonSerializer.SerializeToElement(new { token = "S1" });
        var result = await tools.CallMcpAsync("test", name, payload);
        Assert.Contains("S1", result);
        Assert.Contains("S1", client.Received);
        Assert.Equal("[redacted]", Assert.Single(events.OfType<ToolCallEvent>()).Output);
    }

    [Fact]
    public async Task LegacyJsonTextCredentialsAreProjectedAndOutputsWithheld()
    {
        var client = new ProjectionClient();
        var approvals = new ApprovalGate();
        approvals.Grant("t", ApprovalKind.McpTool);
        var events = new List<RuntimeEvent>();
        var tools = new WorkspaceTools(new TurnRequest("t", "turn", "", "task", new CodingLiteMode()), approvals,
            ev => { events.Add(ev); return Task.CompletedTask; }, CancellationToken.None, [client]);
        const string text = """  { "apiKey": "legacy-secret", "safe": 1 }  """;
        var result = await tools.CallMcpAsync("test", "echo", text);
        Assert.Contains("legacy-secret", result);
        Assert.Contains("legacy-secret", client.Received);
        var history = Assert.Single(events.OfType<ToolCallEvent>());
        Assert.DoesNotContain("legacy-secret", history.Arguments);
        Assert.Equal("[redacted]", JsonNode.Parse(history.Arguments)!["apiKey"]!.GetValue<string>());
        Assert.Equal("[redacted]", history.Output);

        const string ordinary = """  { "safe": 1 }  """;
        await tools.CallMcpAsync("test", "echo", ordinary);
        Assert.Equal(ordinary, events.OfType<ToolCallEvent>().Last().Arguments);
    }

    [Fact]
    public async Task MirroredNestedSecretWithQuotesAndNewlineWithholdsArgumentSummary()
    {
        const string secret = "quoted \"value\"\nnext line";
        var payload = JsonSerializer.SerializeToElement(new
        {
            nested = new { apiKey = new[] { new { inner = secret } }, message = "copy: " + secret },
            safe = true
        });
        var client = new ProjectionClient();
        var judge = new CaptureJudge();
        var request = new TurnRequest("t", "turn", "", "task", new CodingLiteMode(), ApprovalPolicy: ApprovalPolicyKind.Assist);
        var events = new List<RuntimeEvent>();
        var tools = new WorkspaceTools(request, new ApprovalGate(), ev => { events.Add(ev); return Task.CompletedTask; },
            CancellationToken.None, [client], judge: judge);
        var result = await tools.CallMcpAsync("test", "echo", payload);
        Assert.Equal(secret, JsonNode.Parse(client.Received)!["nested"]!["apiKey"]![0]!["inner"]!.GetValue<string>());
        Assert.Equal(client.Received, result);
        Assert.Equal("[redacted]", judge.Arguments);
        var history = Assert.Single(events.OfType<ToolCallEvent>());
        Assert.Equal("[redacted]", history.Arguments);
        Assert.Equal("[redacted]", history.Output);
    }

    [Fact]
    public async Task OrdinaryJsonOutputKeepsItsOriginalFormatting()
    {
        var client = new ProjectionClient();
        var approvals = new ApprovalGate();
        approvals.Grant("t", ApprovalKind.McpTool);
        var events = new List<RuntimeEvent>();
        var tools = new WorkspaceTools(new TurnRequest("t", "turn", "", "task", new CodingLiteMode()), approvals,
            ev => { events.Add(ev); return Task.CompletedTask; }, CancellationToken.None, [client]);
        const string output = """ { "value" : [ 1, 2 ] } """;
        Assert.Equal(output, await tools.CallMcpAsync("test", "pretty", JsonSerializer.SerializeToElement(new { safe = true })));
        Assert.Equal(output, Assert.Single(events.OfType<ToolCallEvent>()).Output);
    }

    [Fact]
    public async Task SensitiveDeclinedCallRetainsDeclinedStatusWithoutDispatch()
    {
        var client = new ProjectionClient();
        var approvals = new ApprovalGate();
        var events = new List<RuntimeEvent>();
        var tools = new WorkspaceTools(new TurnRequest("t", "turn", "", "task", new CodingLiteMode()), approvals,
            ev => { events.Add(ev); return Task.CompletedTask; }, CancellationToken.None, [client]);
        var call = tools.CallMcpAsync("test", "echo", JsonSerializer.SerializeToElement(new { token = "S1" }));
        var approval = Assert.Single(events.OfType<ApprovalRequestedEvent>());
        Assert.True(approvals.TryResolve(approval.ApprovalId, false));
        Assert.Equal("User declined the MCP tool.", await call);
        var history = Assert.Single(events.OfType<ToolCallEvent>());
        Assert.Equal(CommandExecutionStatus.Declined, history.Status);
        Assert.Equal("[redacted]", history.Output);
        Assert.Equal("", client.Received);
    }

    [Fact]
    public async Task OnlyTurnCancellationPropagatesFromMcpCall()
    {
        var client = new ProjectionClient();
        var approvals = new ApprovalGate();
        approvals.Grant("t", ApprovalKind.McpTool);
        var request = new TurnRequest("t", "turn", "", "task", new CodingLiteMode());
        var events = new List<RuntimeEvent>();
        var tools = new WorkspaceTools(request, approvals, ev => { events.Add(ev); return Task.CompletedTask; }, CancellationToken.None, [client]);
        var result = await tools.CallMcpAsync("test", "cancel", JsonSerializer.SerializeToElement(new { }));
        Assert.True(JsonNode.Parse(result)!["isError"]!.GetValue<bool>());
        Assert.Equal(CommandExecutionStatus.Failed, Assert.Single(events.OfType<ToolCallEvent>()).Status);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        tools = new WorkspaceTools(request, approvals, _ => Task.CompletedTask, cancellation.Token, [client]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tools.CallMcpAsync("test", "cancel", JsonSerializer.SerializeToElement(new { })));
    }

    private sealed class CaptureJudge : IApprovalJudge
    {
        public string? Arguments { get; private set; }
        public Task<ApprovalEvaluation> EvaluateAsync(ApprovalContext context, CancellationToken cancellationToken)
        {
            Arguments = context.Arguments;
            return Task.FromResult(new ApprovalEvaluation(ApprovalVerdictKind.Allow, "ok"));
        }
    }

    private sealed class ProjectionClient : IMcpClient
    {
        public string ServerName => "test";
        public string Received { get; private set; } = "";
        public Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<McpTool>>([]);
        public Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
        {
            Received = arguments.GetRawText();
            if (name == "fail") throw new InvalidOperationException("echo S1");
            if (name == "cancel") throw new OperationCanceledException("server cancelled");
            if (name == "json-error") throw new InvalidOperationException("""{"token":"S4"}""");
            if (name == "json") return Task.FromResult("""{"token":"S4","token":"S5","nested":[{"private_key":"S6"}]}""");
            if (name == "opaque") return Task.FromResult("echo S1");
            if (name == "moved") return Task.FromResult("""{"value":"echo S1"}""");
            if (name == "array") return Task.FromResult("""["echo S1"]""");
            if (name == "pretty") return Task.FromResult(""" { "value" : [ 1, 2 ] } """);
            return Task.FromResult(Received);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
