using System.Net;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Janus.Runtime;

internal sealed class McpHttpClient : IMcpClient
{
    private static readonly TimeSpan DiscoveryTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CallTimeout = TimeSpan.FromMinutes(2);
    private static readonly HashSet<string> TransportHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Accept", "Origin", "Connection", "Keep-Alive", "Transfer-Encoding", "Upgrade", "TE", "Trailer",
        "Expect", "Last-Event-ID"
    };

    private readonly HttpClient _http;
    private readonly HttpClientTransportOptions _transport;
    private readonly SemaphoreSlim _connect = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _shutdown;
    private Connection? _connection;
    private int _disposed;

    public McpHttpClient(string name, Uri endpoint, bool legacySse, IReadOnlyDictionary<string, string> headers)
    {
        using var request = new HttpRequestMessage();
        foreach (var (key, value) in headers)
        {
            if (!ValidHeaderName(key) || !ValidHeaderValue(value) ||
                !request.Headers.TryAddWithoutValidation(key, value))
                throw new ArgumentException("Invalid MCP HTTP credential header.");
        }

        ServerName = name;
        _shutdown = _lifetime.Token;
        _http = new HttpClient(new EndpointHandler(endpoint)) { Timeout = CallTimeout };
        _transport = new HttpClientTransportOptions
        {
            Name = name,
            Endpoint = endpoint,
            TransportMode = legacySse ? HttpTransportMode.Sse : HttpTransportMode.StreamableHttp,
            ConnectionTimeout = DiscoveryTimeout,
            AdditionalHeaders = headers.ToDictionary(StringComparer.OrdinalIgnoreCase)
        };
    }

    public string ServerName { get; }

    internal static bool ValidHeaderName(string name) => name.Length is > 0 and <= 128 &&
        name.All(ch => char.IsAsciiLetterOrDigit(ch) || "!#$%&'*+-.^_`|~".Contains(ch)) &&
        !name.StartsWith("Mcp-", StringComparison.OrdinalIgnoreCase) &&
        !name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) &&
        !name.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) && !TransportHeaders.Contains(name);

    internal static bool ValidHeaderValue(string value) => value.Length is > 0 and <= 16 * 1024 && value.All(ch => ch is >= ' ' and <= '~');

    public Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken) =>
        RunAsync<IReadOnlyList<McpTool>>(async (client, token) =>
        {
            var tools = await client.ListToolsAsync(cancellationToken: token).ConfigureAwait(false);
            return tools.Select(tool => tool.ProtocolTool)
                .Where(tool => !string.IsNullOrWhiteSpace(tool.Name) && tool.InputSchema.ValueKind == JsonValueKind.Object &&
                    (!tool.InputSchema.TryGetProperty("type", out var type) || type.ValueKind == JsonValueKind.String && type.ValueEquals("object")))
                .Select(tool => new McpTool(tool.Name, tool.Description ?? tool.Name, tool.InputSchema)).ToArray();
        }, DiscoveryTimeout, cancellationToken);

    public async Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken) =>
        (await CallToolAsync(name, arguments, cancellationToken).ConfigureAwait(false)).TextOrThrow();

    public Task<McpToolResult> CallToolAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("MCP tool arguments must be an object.", nameof(arguments));

        return RunAsync(async (client, token) =>
        {
            var result = await client.CallToolAsync(new CallToolRequestParams
            {
                Name = name,
                Arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)
            }, token).ConfigureAwait(false);
            return new McpToolResult(JsonSerializer.SerializeToElement(result, McpJsonUtilities.ProtocolOptions));
        }, CallTimeout, cancellationToken);
    }

    private async Task<T> RunAsync<T>(Func<McpClient, CancellationToken, Task<T>> run, TimeSpan timeout, CancellationToken cancellationToken)
    {
        _shutdown.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown);
        deadline.CancelAfter(timeout);
        Connection? connection = null;
        try
        {
            connection = await ConnectAsync(deadline.Token).ConfigureAwait(false);
            return await run(connection.Client, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_shutdown.IsCancellationRequested)
        {
            throw new TimeoutException("MCP HTTP request timed out.");
        }
        catch (ClientTransportClosedException)
        {
            if (connection is not null) connection.Closed = true;
            throw new IOException("MCP HTTP connection closed.");
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.NotFound && connection is not null) connection.Closed = true;
            throw new IOException(ex.StatusCode is { } status ? $"MCP HTTP request failed (HTTP {(int)status})." : "MCP HTTP request failed.");
        }
        catch (McpException)
        {
            throw new InvalidOperationException("MCP server rejected the protocol request.");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            throw new InvalidOperationException("Invalid MCP HTTP response.");
        }
    }

    private async Task<Connection> ConnectAsync(CancellationToken cancellationToken)
    {
        await _connect.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_connection is { Closed: false } open && !open.Client.Completion.IsCompleted) return open;
            if (_connection is { } previous)
            {
                _connection = null;
                await previous.Client.DisposeAsync().ConfigureAwait(false);
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(DiscoveryTimeout);
            await using var transport = new HttpClientTransport(_transport, _http);
            var client = await McpClient.CreateAsync(transport, new McpClientOptions
            {
                ClientInfo = new Implementation { Name = "janus", Version = JanusProduct.Version }
            }, cancellationToken: deadline.Token).ConfigureAwait(false);
            return _connection = new Connection(client);
        }
        finally { _connect.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        await _connect.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_connection is { } connection) await connection.Client.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _http.Dispose();
            _lifetime.Dispose();
            _connect.Release();
        }
    }

    private sealed class Connection(McpClient client)
    {
        internal McpClient Client { get; } = client;
        internal volatile bool Closed;
    }

    private sealed class EndpointHandler(Uri endpoint) : DelegatingHandler(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = !endpoint.IsLoopback,
        ConnectTimeout = DiscoveryTimeout
    })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Legacy SSE servers select the POST URL. Keep all requests on the approved origin.
            if (request.RequestUri is not { IsAbsoluteUri: true, UserInfo.Length: 0 } uri ||
                uri.Scheme != endpoint.Scheme || uri.IdnHost != endpoint.IdnHost || uri.Port != endpoint.Port)
                throw new HttpRequestException("MCP HTTP endpoint changed origin.");

            return request.Method == HttpMethod.Delete ? DisconnectAsync(request, cancellationToken) : base.SendAsync(request, cancellationToken);
        }

        private async Task<HttpResponseMessage> DisconnectAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            return await base.SendAsync(request, deadline.Token).ConfigureAwait(false);
        }
    }
}
