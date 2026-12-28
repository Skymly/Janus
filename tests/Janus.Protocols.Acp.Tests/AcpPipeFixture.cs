using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Janus.Host;
using Janus.Runtime;
using Xunit;

namespace Janus.Protocols.Acp.Tests;

internal sealed record PromptRun(JsonObject Result, IReadOnlyList<string> Updates, int Permissions);

internal sealed class AcpPipeFixture : IAsyncDisposable
{
    private readonly JanusHost? _host;
    private readonly IAsyncDisposable? _attached;
    private readonly IAhpClient _client;
    private readonly AcpAgent _agent;
    private readonly Pipe _inbound;
    private readonly Pipe _outbound;
    private readonly StreamWriter _toAgent;
    private readonly StreamReader _fromAgent;
    private readonly Task _run;
    private Task _pump;
    private readonly Channel<JsonObject?> _incoming = Channel.CreateUnbounded<JsonObject?>();
    private readonly List<JsonObject> _inbox = [];
    private readonly object _inboxGate = new();
    private int _nextId = 1;

    private AcpPipeFixture(
        JanusHost? host,
        IAhpClient client,
        IAsyncDisposable? attached,
        AcpAgent agent,
        Pipe inbound,
        Pipe outbound,
        StreamWriter toAgent,
        StreamReader fromAgent,
        Task run,
        Task pump,
        string dataDirectory,
        string workspace)
    {
        _host = host;
        _client = client;
        _attached = attached;
        _agent = agent;
        _inbound = inbound;
        _outbound = outbound;
        _toAgent = toAgent;
        _fromAgent = fromAgent;
        _run = run;
        _pump = pump;
        DataDirectory = dataDirectory;
        Workspace = workspace;
    }

    public JanusHost Host => _host ?? throw new InvalidOperationException("Attached ACP fixture has no local Host.");
    public IAhpClient Client => _client;
    internal void Resync(Janus.Ahp.HostState snapshot) => _agent.ReconcileSnapshot(snapshot);
    public bool OwnsHost => _attached is null;
    private int _permissions;
    public int PermissionCount => Volatile.Read(ref _permissions);
    public string DataDirectory { get; }
    public string Workspace { get; }

    public static AcpPipeFixture Start(string? dataDirectory = null, ITurnEngine? engine = null,
        Func<ProviderResolution>? providers = null, Action<int>? onStdioStart = null)
    {
        var root = dataDirectory ?? Path.Combine(Path.GetTempPath(), "janus-acp-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(root, "ws");
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello" + Environment.NewLine);

        var inbound = new Pipe();
        var outbound = new Pipe();
        // Observe the actual Host-owned process, independently of the time
        // the script takes to initialize its runtime or publish a PID file.
        IMcpClient? StartMcp(McpStartRequest request)
        {
            var client = JanusHost.StartMcp(request);
            if (client is McpStdioClient stdio) onStdioStart?.Invoke(stdio.ProcessId);
            return client;
        }
        var host = new JanusHost(root, engine ?? new ScriptedTurnEngine(), providers, StartMcp);
        var agent = new AcpAgent(host);
        var fromAgent = new StreamReader(outbound.Reader.AsStream(), new UTF8Encoding(false));
        var run = agent.RunAsync(inbound.Reader.AsStream(), outbound.Writer.AsStream(), CancellationToken.None);
        var fixture = new AcpPipeFixture(
            host,
            host,
            attached: null,
            agent,
            inbound,
            outbound,
            new StreamWriter(inbound.Writer.AsStream()) { AutoFlush = true, NewLine = "\n" },
            fromAgent,
            run,
            Task.CompletedTask,
            root,
            workspace);
        fixture._pump = fixture.PumpAsync();
        return fixture;
    }

    public static Task<AcpPipeFixture> StartAsync(string? dataDirectory = null, ITurnEngine? engine = null) =>
        Task.FromResult(Start(dataDirectory, engine));

    public static async Task<AcpPipeFixture> AttachAsync(string dataDirectory, string workspace, int port)
    {
        var inbound = new Pipe();
        var outbound = new Pipe();
        var attached = await LocalAhp.ListenOrAttachAsync(dataDirectory, new ScriptedTurnEngine(), port);
        if (attached.OwnsHost)
        {
            await attached.DisposeAsync();
            throw new InvalidOperationException("Expected an existing Host on this port.");
        }

        var agent = new AcpAgent(attached.Client);
        var fromAgent = new StreamReader(outbound.Reader.AsStream(), new UTF8Encoding(false));
        var run = agent.RunAsync(inbound.Reader.AsStream(), outbound.Writer.AsStream(), CancellationToken.None);
        var fixture = new AcpPipeFixture(
            host: null,
            attached.Client,
            attached,
            agent,
            inbound,
            outbound,
            new StreamWriter(inbound.Writer.AsStream()) { AutoFlush = true, NewLine = "\n" },
            fromAgent,
            run,
            Task.CompletedTask,
            dataDirectory,
            workspace);
        fixture._pump = fixture.PumpAsync();
        return fixture;
    }

    public async Task<JsonObject> RequestAsync(string method, object? @params)
    {
        var id = _nextId++;
        await SendAsync(JsonRpcNdjson.Request(id, method, Serialize(@params)));
        var envelope = await WaitForAsync(message =>
            JsonRpcNdjson.TryGetIntId(message["id"], out var received) && received == id && message["method"] is null);
        if (envelope["error"] is JsonObject error)
        {
            throw new InvalidOperationException(error.ToJsonString());
        }

        return Assert.IsType<JsonObject>(envelope["result"]);
    }

    public Task NotifyAsync(string method, object? @params) =>
        SendAsync(JsonRpcNdjson.Notification(method, Serialize(@params)));

    public Task SendRawAsync(string line) => _toAgent.WriteLineAsync(line);

    public Task RespondAsync(JsonNode? id, object result) =>
        SendAsync(JsonRpcNdjson.Success(id?.DeepClone(), Serialize(result)));

    public async Task<PromptRun> PromptUntilDoneAsync(string sessionId, object[] prompt, bool approve = true, string optionId = "allow_once")
    {
        var promptTask = RequestAsync("session/prompt", new { sessionId, prompt });
        var updates = new List<string>();
        var permissions = 0;
        while (!promptTask.IsCompleted)
        {
            JsonObject message;
            try
            {
                message = await WaitForAsync(m => m["method"]?.GetValue<string>() is "session/update" or "session/request_permission", TimeSpan.FromMilliseconds(200));
            }
            catch (TimeoutException)
            {
                continue;
            }

            var method = message["method"]?.GetValue<string>();
            if (method == "session/update")
            {
                updates.Add(message["params"]!["update"]!["sessionUpdate"]!.GetValue<string>());
                continue;
            }

            if (method == "session/request_permission")
            {
                permissions++;
                var options = message["params"]!["options"]!.AsArray()
                    .Select(option => option!["optionId"]!.GetValue<string>())
                    .ToArray();
                Assert.Contains("allow_once", options);
                Assert.Contains("reject_once", options);
                Assert.Contains("allow_always", options);
                if (approve)
                {
                    await RespondAsync(message["id"]!, new
                    {
                        outcome = new { outcome = "selected", optionId }
                    });
                }
            }
        }

        return new PromptRun(await promptTask, updates, permissions);
    }

    public void InjectNullInbound() =>
        _incoming.Writer.TryWrite(null);

    public Task<JsonObject> WaitForAsync(Func<JsonObject, bool> match) =>
        WaitForAsync(match, TimeSpan.FromSeconds(8));

    public async Task<JsonObject> WaitForAsync(Func<JsonObject, bool> match, TimeSpan timeout)
    {
        var start = DateTime.UtcNow;
        while (DateTime.UtcNow - start < timeout)
        {
            lock (_inboxGate)
            {
                for (var i = 0; i < _inbox.Count; i++)
                {
                    if (match(_inbox[i]))
                    {
                        var found = _inbox[i];
                        _inbox.RemoveAt(i);
                        return found;
                    }
                }
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
            try
            {
                var message = await _incoming.Reader.ReadAsync(cts.Token);
                if (message is null)
                {
                    continue;
                }

                if (match(message))
                {
                    return message;
                }

                lock (_inboxGate)
                {
                    _inbox.Add(message);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        throw new TimeoutException("ACP message not received.");
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _toAgent.DisposeAsync();
            await _inbound.Writer.CompleteAsync();
        }
        catch (IOException)
        {
        }

        Exception? failure = null;
        try { await _run.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (Exception ex) { failure = ex; }
        _agent.Dispose();
        await _outbound.Writer.CompleteAsync();
        try { await _pump.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (Exception ex) { failure ??= ex; }
        _fromAgent.Dispose();
        if (_attached is not null)
        {
            await _attached.DisposeAsync();
        }
        else if (_host is not null)
        {
            await _host.DisposeAsync();
        }
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private async Task PumpAsync()
    {
        try
        {
            while (await _fromAgent.ReadLineAsync() is { } line)
            {
                var message = JsonRpcNdjson.Parse(line);
                Assert.NotNull(message);

                Assert.Equal("2.0", message["jsonrpc"]!.GetValue<string>());
                if (message["method"]?.GetValue<string>() == "session/request_permission")
                    Interlocked.Increment(ref _permissions);
                await _incoming.Writer.WriteAsync(message);
            }
        }
        catch (Exception ex)
        {
            _incoming.Writer.TryComplete(ex);
            throw;
        }
        finally
        {
            _incoming.Writer.TryComplete();
        }
    }

    public List<JsonObject> TakeInbox(Func<JsonObject, bool> match)
    {
        lock (_inboxGate)
        {
            var taken = _inbox.Where(match).ToList();
            _inbox.RemoveAll(message => match(message));
            return taken;
        }
    }

    private Task SendAsync(JsonObject message) =>
        _toAgent.WriteLineAsync(JsonRpcNdjson.Encode(message));

    private static JsonNode? Serialize(object? value) =>
        value is null ? null : JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(value));
}
