using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Janus.Tests.Shared;

namespace Janus.Host.Tests;

public class McpCredentialsTests
{
    [Fact]
    public async Task ProtectedCredentialsAreSeparateBoundToDefinitionAndNeverProjectedAsValues()
    {
        using var files = new McpPhase1Files();
        files.Define("secure", "echo", "account");
        files.Define("other", "echo", "account");
        await using var host = files.Host(new McpHeldEngine(), []);
        var thread = host.CreateSession("Credentials", files.Workspace);
        var definition = files.Row(host, thread, "secure");
        Assert.False(definition.Credentials.Single().Available);
        const string secret = "mcp-private-sentinel-647291";
        var ok = host.SaveMcpCredential(thread, definition.DefinitionId, definition.ConfigHash, "API_TOKEN", secret, out var error);
        if (!OperatingSystem.IsWindows())
        {
            Assert.False(ok);
            Assert.False(Directory.Exists(Path.Combine(files.Data, "credentials")));
            return;
        }
        Assert.True(ok, error);
        var credential = files.Row(host, thread, "secure").Credentials.Single();
        Assert.True(credential.Available);
        Assert.True(credential.Stored);
        Assert.False(files.Row(host, thread, "secure").Trusted);
        Assert.True(host.TryDescribeMcpDefinition(thread, definition.DefinitionId, definition.ConfigHash, out var preview, out error), error);
        Assert.Contains("account", preview);
        Assert.DoesNotContain(secret, preview);
        var path = Directory.GetFiles(Path.Combine(files.Data, "credentials", "mcp"), "*.bin").Single();
        var cipher = File.ReadAllBytes(path);
        Assert.False(Encoding.UTF8.GetString(cipher).Contains(secret, StringComparison.Ordinal));
        Assert.Throws<CryptographicException>(() =>
        {
            if (OperatingSystem.IsWindows()) ProtectedData.Unprotect(cipher, Encoding.UTF8.GetBytes("Janus.ProviderKey/v1/openai"), DataProtectionScope.CurrentUser);
        });
        var other = files.Row(host, thread, "other");
        Assert.False(other.Credentials.Single().Available);
        Assert.True(host.SaveMcpCredential(thread, other.DefinitionId, other.ConfigHash, "API_TOKEN", "other-private", out error), error);
        var otherPath = Directory.GetFiles(Path.Combine(files.Data, "credentials", "mcp"), "*.bin").Single(file => file != path);
        File.Copy(path, otherPath, overwrite: true);
        Assert.False(files.Row(host, thread, "other").Credentials.Single().Available);
        files.Define("secure", "changed-executable", "account");
        var changed = files.Row(host, thread, "secure");
        Assert.Equal(definition.DefinitionId, changed.DefinitionId);
        Assert.NotEqual(definition.ConfigHash, changed.ConfigHash);
        Assert.False(changed.Credentials.Single().Available);
        Assert.False(host.SaveMcpCredential(thread, definition.DefinitionId, definition.ConfigHash, "API_TOKEN", secret, out _));
        Assert.False(host.SaveMcpCredential(thread, changed.DefinitionId, changed.ConfigHash, "UNKNOWN", secret, out error));
        Assert.DoesNotContain(secret, error);
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(files.Discover(host, thread)));
        Assert.DoesNotContain(secret, File.ReadAllText(Path.Combine(files.Data, "rollout.jsonl")));
    }

    [Fact]
    public async Task EnvironmentFallbackAndRotationAreFrozenPerTurnAndDoNotReuseStaleConnections()
    {
        using var files = new McpPhase1Files();
        var source = "JANUS_MCP_CREDENTIAL_TEST_" + Guid.NewGuid().ToString("N");
        files.Define("secure", "echo", "account", source);
        var engine = new McpHeldEngine();
        var clients = new List<McpSpy>();
        var parentValue = Environment.GetEnvironmentVariable("API_TOKEN");
        Environment.SetEnvironmentVariable(source, "first-private-7310");
        try
        {
            await using var host = files.Host(engine, clients);
            var one = host.CreateSession("One", files.Workspace);
            var two = host.CreateSession("Two", files.Workspace);
            var definition = files.Trust(host, one, "secure");
            Assert.True(host.TryStartTurn(one, "first snapshot", out var error), error);
            var old = (await engine.Received(host, one)).Extra.Single();
            Environment.SetEnvironmentVariable(source, "second-private-7310");
            Assert.Equal("[redacted]", await old.CallAsync("echo", "x", CancellationToken.None));
            Assert.Equal("first-private-7310", clients.Single().Environment["API_TOKEN"]);
            Assert.True(host.TryStartTurn(two, "second snapshot", out error), error);
            Assert.Equal("[redacted]", await (await engine.Received(host, two)).Extra.Single().CallAsync("echo", "x", CancellationToken.None));
            Assert.Equal(2, clients.Count);
            Assert.Equal("second-private-7310", clients[1].Environment["API_TOKEN"]);
            Assert.Equal(definition.ConfigHash, files.Row(host, one, "secure").ConfigHash);
            Assert.True(files.Row(host, one, "secure").Trusted);
            Assert.False(clients[0].Disposed);
            await engine.Finish(host, one);
            await McpPhase1Files.WaitFor(() => clients[0].Disposed);
            Assert.False(clients[1].Disposed);
            Assert.True(Environment.GetEnvironmentVariable("API_TOKEN") == parentValue);
        }
        finally { Environment.SetEnvironmentVariable(source, null); }
    }

    [Fact]
    public async Task McpSecretsSupportUnicodeAndMultilineWithoutChangingProviderKeyValidation()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var files = new McpPhase1Files();
        files.Define("secure", "echo", "account");
        var engine = new McpHeldEngine();
        var clients = new List<McpSpy>();
        await using var host = files.Host(engine, clients);
        var thread = host.CreateSession("Unicode secret", files.Workspace);
        var definition = files.Trust(host, thread, "secure");
        const string secret = "令牌\nquoted=\"value\"";
        Assert.False(PilotKeyStore.IsValidKey(secret));
        Assert.True(host.SaveMcpCredential(thread, definition.DefinitionId, definition.ConfigHash, "API_TOKEN", secret, out var error), error);
        Assert.True(host.TryStartTurn(thread, "snapshot", out error), error);
        var client = (await engine.Received(host, thread)).Extra.Single();
        Assert.Equal("[redacted]", await client.CallAsync("echo", "x", CancellationToken.None));
        Assert.True(clients[0].Environment["API_TOKEN"] == secret);
        var escaped = JsonSerializer.Serialize(new { nested = new[] { secret } });
        Assert.DoesNotContain(secret, client.Redact(escaped));
        Assert.Contains("[redacted]", client.Redact(escaped));
        Assert.False(host.SaveMcpCredential(thread, definition.DefinitionId, definition.ConfigHash, "API_TOKEN", "bad\0secret", out _));
        Assert.False(host.SaveMcpCredential(thread, definition.DefinitionId, definition.ConfigHash, "API_TOKEN", new string('x', 16385), out _));
        Assert.True(files.Row(host, thread, "secure").Credentials.Single().Stored);
    }

    [Fact]
    public async Task LocalRotationAndRemovalWaitForOldTurnsAndInFlightCalls()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var files = new McpPhase1Files();
        files.Define("secure", "echo", "account");
        var engine = new McpHeldEngine();
        var clients = new List<McpSpy>();
        await using var host = files.Host(engine, clients);
        var one = host.CreateSession("One", files.Workspace);
        var two = host.CreateSession("Two", files.Workspace);
        var definition = files.Trust(host, one, "secure");
        Assert.True(host.SaveMcpCredential(one, definition.DefinitionId, definition.ConfigHash, "API_TOKEN", "old-private", out var error), error);
        Assert.True(host.TryStartTurn(one, "old", out error), error);
        var old = (await engine.Received(host, one)).Extra.Single();
        await old.ListToolsAsync(CancellationToken.None);
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        clients[0].Pending = pending;
        var call = old.CallAsync("echo", "x", CancellationToken.None);
        Assert.True(host.SaveMcpCredential(one, definition.DefinitionId, definition.ConfigHash, "API_TOKEN", "new-private", out error), error);
        Assert.False(clients[0].Disposed);
        Assert.True(host.TryStartTurn(two, "new", out error), error);
        var fresh = (await engine.Received(host, two)).Extra.Single();
        Assert.Equal("[redacted]", await fresh.CallAsync("echo", "x", CancellationToken.None));
        Assert.Equal("new-private", clients[1].Environment["API_TOKEN"]);
        await engine.Finish(host, one);
        Assert.False(clients[0].Disposed);
        pending.TrySetResult("old-private");
        Assert.Equal("[redacted]", await call);
        await McpPhase1Files.WaitFor(() => clients[0].Disposed);
        Assert.True(host.ForgetMcpCredential(two, definition.DefinitionId, definition.ConfigHash, "API_TOKEN", out error), error);
        Assert.False(clients[1].Disposed);
        Assert.Equal("[redacted]", await fresh.CallAsync("echo", "x", CancellationToken.None));
        await engine.Finish(host, two);
        await McpPhase1Files.WaitFor(() => clients[1].Disposed);
        var missing = files.Row(host, two, "secure");
        Assert.True(missing.Trusted);
        Assert.False(missing.Credentials.Single().Available);
        Assert.Equal(McpAvailability.CredentialMissing, missing.Reason);
        Assert.True(host.TryStartTurn(two, "missing credential", out error), error);
        Assert.Empty((await engine.Received(host, two)).Extra);
        Assert.Equal(2, clients.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KnownCredentialsAreRedactedFromArgumentsApprovalsOutputsErrorsAndRollout(bool asynchronousFailure)
    {
        using var files = new McpPhase1Files();
        var source = "JANUS_MCP_CREDENTIAL_TEST_" + Guid.NewGuid().ToString("N");
        const string secret = "private-quoted-\"\\-461092";
        files.Define("secure", "echo", env: source);
        Environment.SetEnvironmentVariable(source, secret);
        var engine = new CredentialCallEngine(secret);
        var clients = new List<McpSpy>();
        try
        {
            await using var host = new JanusHost(files.Data, engine, null, request =>
            {
                var spy = new McpSpy(request) { AsyncFailure = asynchronousFailure };
                clients.Add(spy);
                return spy;
            });
            var thread = host.CreateSession("Projection", files.Workspace);
            files.Trust(host, thread, "secure");
            Assert.True(host.TryStartTurn(thread, "exercise tools", out var error), error);
            await McpPhase1Files.WaitFor(() => host.FindActiveTurn(thread)?.Items.OfType<Item.Approval>().Any(a => a.status.IsPending) == true);
            var approval = host.FindActiveTurn(thread)!.Items.OfType<Item.Approval>().Single(a => a.status.IsPending);
            Assert.Empty(clients);
            Assert.True(host.ResolveApproval(thread, approval.approvalId, Janus.Runtime.ApprovalDecision.AcceptForSession));
            await McpPhase1Files.WaitFor(() => !host.IsTurnActive(thread));
            var calls = host.FindSession(thread)!.Turns.Single().Items.OfType<Item.ToolCall>().ToArray();
            Assert.Equal(2, calls.Length);
            Assert.Contains(calls, call => call.status.IsFailed);
            Assert.Contains(calls, call => call.status.IsCompleted);
            Assert.Equal("prefix " + secret, clients[0].LastArguments.GetProperty("ordinary").GetProperty("values")[0].GetString());
            foreach (var call in calls)
            {
                using var args = JsonDocument.Parse(call.arguments);
                Assert.Contains("[redacted]", call.arguments);
            }
            var snapshot = JsonSerializer.Serialize(Codec.hostStateToDto(host.Snapshot));
            var rollout = File.ReadAllText(Path.Combine(files.Data, "rollout.jsonl"));
            foreach (var value in new[] { secret, JsonSerializer.Serialize(secret)[1..^1] })
            {
                Assert.DoesNotContain(value, snapshot);
                Assert.DoesNotContain(value, rollout);
                Assert.DoesNotContain(value, string.Join("\n", engine.Results));
            }
        }
        finally { Environment.SetEnvironmentVariable(source, null); }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"API_TOKEN\":null}")]
    [InlineData("{\"API_TOKEN\":\"inline-secret\"}")]
    [InlineData("{\"API_TOKEN\":{}}")]
    [InlineData("{\"API_TOKEN\":{\"local\":\"../escape\"}}")]
    [InlineData("{\"API_TOKEN\":{\"env\":\"BAD=NAME\"}}")]
    [InlineData("{\"API_TOKEN\":{\"local\":\"key\",\"secret\":\"inline-secret\"}}")]
    [InlineData("{\"API_TOKEN\":{\"env\":\"A\"},\"api_token\":{\"env\":\"B\"}}")]
    public async Task CredentialSchemaRejectsInlineValuesAndMalformedReferences(string credentials)
    {
        using var files = new McpPhase1Files();
        files.DefineRaw("bad", "{\"command\":\"echo\",\"credentials\":" + credentials + "}");
        files.DefineRaw("good", """{"command":"echo"}""");
        await using var host = files.Host(new McpHeldEngine(), []);
        var thread = host.CreateSession("Schema", files.Workspace);
        var result = files.Discover(host, thread);
        Assert.Equal("good", Assert.Single(result.Definitions).Name);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Location.EndsWith("bad.json", StringComparison.Ordinal));
        Assert.DoesNotContain("inline-secret", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task MissingCredentialsAndSaveFailuresAreObservableWithoutStartingTheServer()
    {
        using var files = new McpPhase1Files();
        files.Define("secure", "echo", "account");
        files.DefineRaw("good", """{"command":"echo"}""");
        var engine = new McpHeldEngine();
        var clients = new List<McpSpy>();
        await using var host = files.Host(engine, clients);
        var thread = host.CreateSession("Missing", files.Workspace);
        var definition = files.Trust(host, thread, "secure");
        files.Trust(host, thread, "good");
        Assert.True(host.TryStartTurn(thread, "available siblings", out var error), error);
        Assert.Equal("good", Assert.Single((await engine.Received(host, thread)).Extra).ServerName);
        Assert.Empty(clients);
        Assert.Equal(McpAvailability.CredentialMissing, files.Row(host, thread, "secure").Reason);
        Directory.CreateDirectory(Path.Combine(files.Data, "credentials"));
        File.WriteAllText(Path.Combine(files.Data, "credentials", "mcp"), "blocked");
        Assert.False(host.SaveMcpCredential(thread, definition.DefinitionId, definition.ConfigHash, "API_TOKEN", "PRIVATE-FAILURE-SENTINEL", out error));
        Assert.DoesNotContain("PRIVATE-FAILURE-SENTINEL", error);
        Assert.False(files.Row(host, thread, "secure").Credentials.Single().Stored);
        var malformed = new JsonObject { ["threadId"] = thread, ["definitionId"] = definition.DefinitionId, ["configHash"] = definition.ConfigHash, ["variable"] = "API_TOKEN", ["secret"] = 42 };
        Assert.False(Assert.IsType<OkResult>(AhpMethods.Dispatch(host, AhpMethods.McpCredentialSave, malformed)).Ok);
    }

    private sealed class CredentialCallEngine(string secret) : ITurnEngine
    {
        internal List<string> Results { get; } = [];
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals, SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
            var channel = Channel.CreateUnbounded<RuntimeEvent>();
            var worker = Task.Run(async () =>
            {
                try
                {
                    var tools = new WorkspaceTools(request, approvals, ev => channel.Writer.WriteAsync(ev, cancellationToken).AsTask(), cancellationToken, request.Extra);
                    var args = JsonSerializer.SerializeToElement(new { ordinary = new { values = new[] { "prefix " + secret } } });
                    Results.Add(await tools.CallMcpAsync("secure", "echo", args));
                    Results.Add(await tools.CallMcpAsync("secure", "fail-" + secret, args));
                    channel.Writer.TryComplete();
                }
                catch (Exception ex) { channel.Writer.TryComplete(ex); }
            }, cancellationToken);
            await foreach (var ev in channel.Reader.ReadAllAsync(cancellationToken)) yield return ev;
            await worker;
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
        }
    }
}

internal sealed class McpPhase1Files : IDisposable, IAsyncDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "janus-mcp-phase1-" + Guid.NewGuid().ToString("N"));
    internal string Data => Path.Combine(_root, "data");
    internal string Workspace => Path.Combine(_root, "workspace");
    internal McpPhase1Files() { Directory.CreateDirectory(Data); Directory.CreateDirectory(Workspace); }
    internal void DefineRaw(string name, string json)
    {
        var directory = Path.Combine(Workspace, ".janus", "mcp");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name + ".json"), json);
    }
    internal void Define(string name, string command, string? local = null, string? env = null) =>
        DefineRaw(name, JsonSerializer.Serialize(new { command, credentials = new { API_TOKEN = new { local, env } } }));
    internal JanusHost Host(ITurnEngine engine, List<McpSpy> clients) => new(Data, engine, null, request =>
    {
        var spy = new McpSpy(request);
        clients.Add(spy);
        return spy;
    });
    internal McpDiscoveryResult Discover(IAhpClient client, string thread)
    {
        Assert.True(client.TryDiscoverSessionMcp(thread, out var result, out var error), error);
        return result;
    }
    internal McpDefinitionInfo Row(IAhpClient client, string thread, string name) => Discover(client, thread).Definitions.Single(row => row.Name == name && row.IsPreferred);
    internal McpDefinitionInfo Trust(IAhpClient client, string thread, string name)
    {
        var row = Row(client, thread, name);
        Assert.True(client.SetMcpDefinitionTrust(thread, row.DefinitionId, row.ConfigHash, true, out var error), error);
        return row;
    }
    internal static async Task WaitFor(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }
    public void Dispose() => Directory.Delete(_root, true);
    public ValueTask DisposeAsync() => new(McpTestDirectory.DeleteAsync(_root));
}

internal sealed class McpHeldEngine : ITurnEngine
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<TurnRequest>> _received = new();
    private TaskCompletionSource<TurnRequest> Receipt(string turnId) =>
        _received.GetOrAdd(turnId, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
    internal Task<TurnRequest> Received(IAhpClient client, string id) =>
        Receipt(client.FindActiveTurn(id)!.Id).Task.WaitAsync(TimeSpan.FromSeconds(5));
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _release = new();
    internal async Task Finish(IAhpClient client, string thread)
    {
        await Received(client, thread);
        _release[thread].TrySetResult();
        await McpPhase1Files.WaitFor(() => !client.IsTurnActive(thread));
    }
    public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals, SteerMailbox mailbox,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _release[request.SessionId] = release;
        Receipt(request.TurnId).SetResult(request);
        yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
        await release.Task.WaitAsync(cancellationToken);
        yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
    }
}

internal sealed class McpSpy(McpStartRequest request) : IMcpClient
{
    private int _disposed;
    private int _calls;
    internal IReadOnlyDictionary<string, string> Environment => request.Environment;
    internal string Command => request.Command;
    internal bool Disposed => Volatile.Read(ref _disposed) != 0;
    internal int Calls => Volatile.Read(ref _calls);
    internal JsonElement LastArguments { get; private set; }
    internal TaskCompletionSource<string>? Pending { get; set; }
    internal bool AsyncFailure { get; init; }
    public string ServerName => request.Name;
    public Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<McpTool>>([new("echo", "echo")]);
    public Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        LastArguments = arguments.Clone();
        var secret = Environment.GetValueOrDefault("API_TOKEN") ?? Command;
        if (name.StartsWith("fail", StringComparison.Ordinal))
        {
            var error = new InvalidOperationException("failure " + secret);
            if (AsyncFailure) return Task.FromException<string>(error);
            throw error;
        }
        return Pending?.Task ?? Task.FromResult(secret);
    }
    public ValueTask DisposeAsync() { Interlocked.Exchange(ref _disposed, 1); return ValueTask.CompletedTask; }
}
