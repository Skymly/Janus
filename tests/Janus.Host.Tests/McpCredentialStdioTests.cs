using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Janus.Tests.Shared;
using Microsoft.Extensions.AI;

namespace Janus.Host.Tests;

[Collection("MCP stdio processes")]
public class McpCredentialStdioTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RealProcessReceivesCredentialWhileApprovalAndRevocationStillGuardCalls(bool revokeBeforeApproval, bool nestedKey)
    {
        await using var files = new McpPhase1Files();
        var audit = Path.Combine(files.Data, "credential-audit.txt");
        var source = "JANUS_MCP_CREDENTIAL_TEST_" + Guid.NewGuid().ToString("N");
        const string secret = "stdio-private-sentinel-547183";
        var command = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe") : "pwsh";
        files.DefineRaw("secure", JsonSerializer.Serialize(new
        {
            command,
            args = new[] { "-NoProfile", "-NonInteractive", "-File", Path.Combine(AppContext.BaseDirectory, "McpCredentialFixture.ps1"), "-AuditPath", audit },
            credentials = new { API_TOKEN = new { local = "account", env = source } }
        }));
        var model = new ProbeModel(nestedKey);
        var processId = 0;
        Environment.SetEnvironmentVariable(source, "fallback-private-sentinel");
        try
        {
            await using (var host = new JanusHost(files.Data, new CodingLiteTurnEngine(model), null, request =>
            {
                var client = McpStdioClient.Start(request.Command, request.Arguments, request.Name, request.Environment, request.Workspace);
                Volatile.Write(ref processId, client.ProcessId);
                return client;
            }))
            {
                var thread = host.CreateSession("Real credentials", files.Workspace);
                var definition = files.Trust(host, thread, "secure");
                var expected = OperatingSystem.IsWindows() ? secret : "fallback-private-sentinel";
                if (OperatingSystem.IsWindows())
                    Assert.True(host.SaveMcpCredential(thread, definition.DefinitionId, definition.ConfigHash, "API_TOKEN", secret, out var saveError), saveError);
                Assert.Equal(0, processId);
                Assert.True(host.TryStartTurn(thread, "probe", out var error), error);
                await McpPhase1Files.WaitFor(() => host.FindActiveTurn(thread)?.Items.OfType<Item.Approval>().Any(item => item.status.IsPending) == true);
                Assert.True(McpHangCommand.IsAlive(Volatile.Read(ref processId)));
                Assert.False(File.Exists(audit));
                var approval = host.FindActiveTurn(thread)!.Items.OfType<Item.Approval>().Single(item => item.status.IsPending);
                if (revokeBeforeApproval)
                {
                    Assert.True(host.SetMcpDefinitionTrust(thread, definition.DefinitionId, definition.ConfigHash, false, out error), error);
                    Assert.False(McpHangCommand.IsAlive(processId));
                }
                Assert.True(host.ResolveApproval(thread, approval.approvalId, true));
                await McpPhase1Files.WaitFor(() => !host.IsTurnActive(thread));
                var call = host.FindSession(thread)!.Turns.Single().Items.OfType<Item.ToolCall>().Single();
                if (revokeBeforeApproval)
                {
                    Assert.True(call.status.IsFailed);
                    Assert.False(File.Exists(audit));
                }
                else
                {
                    Assert.True(call.status.IsCompleted);
                    var expectedHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
                    Assert.Equal(expectedHash, File.ReadAllText(audit).Trim());
                    if (nestedKey) Assert.Equal("[redacted]",call.output);
                    else
                    {
                        using var output = JsonDocument.Parse(call.output);
                        Assert.Equal("[redacted]", output.RootElement.GetProperty("unlabelledValue").GetString());
                        Assert.Equal(expectedHash, output.RootElement.GetProperty("hash").GetString());
                        Assert.Equal(McpDiscovery.Scope(files.Workspace), McpDiscovery.Scope(output.RootElement.GetProperty("cwd").GetString()!));
                        Assert.Equal(3, output.RootElement.GetProperty("payload").GetProperty("items").GetArrayLength());
                    }
                }
                var snapshot = JsonSerializer.Serialize(Codec.hostStateToDto(host.Snapshot));
                var rollout = File.ReadAllText(Path.Combine(files.Data, "rollout.jsonl"));
                // Check every persisted frame, including the initial Running claim.
                Assert.DoesNotContain("test-only-nested-key", rollout);
                Assert.DoesNotContain("test-only-nested-key", snapshot);
                foreach (var value in new[] { secret, "fallback-private-sentinel" })
                {
                    Assert.DoesNotContain(value, snapshot);
                    Assert.DoesNotContain(value, rollout);
                    Assert.DoesNotContain(value, model.Result);
                }
            }
            Assert.False(McpHangCommand.IsAlive(processId));
        }
        finally { Environment.SetEnvironmentVariable(source, null); }
    }

    private sealed class ProbeModel(bool nestedKey) : IChatClient
    {
        private bool _called;
        internal string Result { get; private set; } = "";
        public ChatClientMetadata Metadata { get; } = new("credential-fixture");
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            AIContent content;
            if (_called)
            {
                Result = messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Last().Result!.ToString()!;
                content = new TextContent("done");
            }
            else
            {
                _called = true;
                Assert.Contains(options!.Tools!.OfType<AIFunction>(), tool => tool.Name == "mcp_secure_probe");
                content = new FunctionCallContent("probe", "mcp_secure_probe", new Dictionary<string, object?>
                {
                    ["payload"] = nestedKey
                        ? new { items = new[] { 1, 2, 3 }, nested = new { apiKey = "test-only-nested-key" } }
                        : new { items = new[] { 1, 2, 3 } }
                });
            }
            yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            await Task.CompletedTask;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata) ? Metadata : null;
        public void Dispose() { }
    }
}
