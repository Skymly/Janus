using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Janus.Runtime;

public sealed class McpStdioClient : IMcpClient
{
    private readonly Process _process;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    internal bool Closed => _readerEnded || Volatile.Read(ref _disposed) != 0;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _reader;
    private readonly Task _drain;
    private int _nextId;
    private bool _initialized;
    private volatile bool _readerEnded;
    private int _disposed;

    public string ServerName { get; }

    public int ProcessId => _process.Id;

    private McpStdioClient(string serverName, Process process)
    {
        ServerName = string.IsNullOrWhiteSpace(serverName) ? "env" : serverName;
        _process = process;
        _reader = Task.Run(() => ReadLoopAsync(_lifetime.Token));
        _drain = Task.Run(() => DrainAsync(_process.StandardError, _lifetime.Token));
    }

    public static McpStdioClient Start(string command, string? arguments, string serverName,
        IReadOnlyDictionary<string, string>? environment = null, string? workingDirectory = null)
    {
        var utf8 = new UTF8Encoding(false);
        var start = new ProcessStartInfo
        {
            FileName = command,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = utf8,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8
        };
        McpArguments.Apply(start, arguments);
        if (!string.IsNullOrWhiteSpace(workingDirectory)) start.WorkingDirectory = workingDirectory;
        if (environment is not null)
            foreach (var (name, value) in environment) start.Environment[name] = value;

        var process = Process.Start(start)
            ?? throw new InvalidOperationException("Failed to start MCP server: " + command);
        return new McpStdioClient(serverName, process);
    }

    public async Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken)
    {
        var tools = new List<McpTool>();
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        JsonNode? parameters = null;
        while (true)
        {
            var result = await SendAsync("tools/list", parameters, cancellationToken).ConfigureAwait(false);
            AddPage(result, tools);
            if (result?["nextCursor"] is not { } next) return tools;
            if (next is not JsonValue node || !node.TryGetValue<string>(out var cursor) ||
                string.IsNullOrEmpty(cursor) || !cursors.Add(cursor) || cursors.Count >= 256)
                throw new InvalidOperationException("Invalid or excessive MCP tools/list pagination.");
            parameters = new JsonObject { ["cursor"] = cursor };
        }
    }

    private void AddPage(JsonNode? result, List<McpTool> tools)
    {
        JsonArray array;
        try
        {
            array = result is JsonObject resultObject && resultObject["tools"] is JsonArray valid
                ? valid : throw new InvalidOperationException("Invalid MCP tools/list result.");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or JsonException)
        {
            throw new InvalidOperationException("Invalid MCP tools/list result.");
        }
        foreach (var item in array)
        {
            try
            {
                if (item is not JsonObject obj || obj["name"] is not JsonValue nameValue ||
                    !nameValue.TryGetValue<string>(out var name) || string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var description = obj["description"] is JsonValue descriptionValue &&
                    descriptionValue.TryGetValue<string>(out var descriptionText) ? descriptionText : name;
                if (obj.TryGetPropertyValue("inputSchema", out var schema))
                {
                    if (schema is not JsonObject schemaObject ||
                        (schemaObject.TryGetPropertyValue("type", out var type) &&
                         (type is not JsonValue value || !value.TryGetValue<string>(out var rootType) || rootType != "object")))
                    {
                        Trace.TraceWarning("MCP invalid schema: {0}/{1}", ServerName, name);
                        continue;
                    }
                    tools.Add(new McpTool(name, description, JsonSerializer.SerializeToElement(schemaObject)));
                }
                else
                {
                    tools.Add(new McpTool(name, description));
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or JsonException)
            {
                Trace.TraceWarning("MCP invalid tool: {0}", ServerName);
            }
        }

    }

    public async Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken) =>
        (await CallToolAsync(name, arguments, cancellationToken).ConfigureAwait(false)).TextOrThrow();

    public async Task<McpToolResult> CallToolAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("MCP tool arguments must be an object.", nameof(arguments));
        }
        var result = await SendAsync(
            "tools/call",
            new JsonObject
            {
                ["name"] = name,
                ["arguments"] = JsonSerializer.SerializeToNode(arguments)
            },
            cancellationToken).ConfigureAwait(false);

        return new McpToolResult(JsonSerializer.SerializeToElement(result));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _lifetime.Cancel();
        TryKill();
        await WaitForExitOrTimeoutAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        if (!_process.HasExited)
        {
            // Kill can return before the tree is reaped; try once more before giving up.
            TryKill();
            await WaitForExitOrTimeoutAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }

        try
        {
            await _reader.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
        }

        try
        {
            await _drain.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
        }

        if (!_process.HasExited)
        {
            TryKill();
            await WaitForExitOrTimeoutAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }

        // Process.Dispose does not kill; only drop handles after the child has exited.
        if (_process.HasExited)
        {
            _process.Dispose();
        }

        _gate.Dispose();
        _lifetime.Dispose();
        foreach (var waiter in _pending.Values)
        {
            waiter.TrySetCanceled();
        }
    }

    private void TryKill()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    private async Task WaitForExitOrTimeoutAsync(TimeSpan timeout)
    {
        try
        {
            if (!_process.HasExited)
            {
                await _process.WaitForExitAsync().WaitAsync(timeout).ConfigureAwait(false);
            }
        }
        catch
        {
        }
    }

    private async Task<JsonNode?> SendAsync(string method, JsonNode? @params, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await RpcAsync(method, @params, cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            var result = await RpcLockedAsync(
                "initialize",
                new JsonObject
                {
                    ["protocolVersion"] = "2024-11-05",
                    ["capabilities"] = new JsonObject(),
                    ["clientInfo"] = new JsonObject { ["name"] = "janus", ["version"] = JanusProduct.Version }
                },
                cancellationToken).ConfigureAwait(false);
            if (result is not JsonObject obj || obj["protocolVersion"]?.ToString() != "2024-11-05")
                throw new InvalidDataException("Unsupported MCP protocol version.");
            await WriteAsync(
                new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = "notifications/initialized"
                },
                cancellationToken).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<JsonNode?> RpcAsync(string method, JsonNode? @params, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RpcLockedAsync(method, @params, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<JsonNode?> RpcLockedAsync(string method, JsonNode? @params, CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _nextId);
        var waiter = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiter;
        var message = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method
        };
        if (@params is not null)
        {
            message["params"] = @params.DeepClone();
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_readerEnded)
            {
                throw new IOException("MCP server connection closed.");
            }
            await WriteAsync(message, cancellationToken).ConfigureAwait(false);
            return await waiter.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task WriteAsync(JsonObject message, CancellationToken cancellationToken)
    {
        var json = message.ToJsonString();
        if (json.Contains('\n') || json.Contains('\r'))
        {
            throw new InvalidOperationException("MCP JSON-RPC messages must not contain embedded newlines.");
        }

        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _process.StandardInput.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await _process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(line);
                }
                catch (JsonException)
                {
                    continue;
                }

                using (document)
                {
                    var response = document.RootElement;
                    if (response.ValueKind != JsonValueKind.Object || !response.TryGetProperty("id", out var idValue))
                        continue;
                    // IDs belong to the sender. A reverse request can reuse our pending ID.
                    if (response.TryGetProperty("method", out var method))
                    {
                        if (idValue.ValueKind is not (JsonValueKind.Number or JsonValueKind.String)) continue;
                        var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = JsonSerializer.SerializeToNode(idValue) };
                        if (method.ValueKind == JsonValueKind.String && method.GetString() == "ping")
                            reply["result"] = new JsonObject();
                        else
                            reply["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" };
                        await WriteAsync(reply, cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                    if (idValue.ValueKind != JsonValueKind.Number ||
                        !idValue.TryGetInt32(out var id) || !_pending.TryRemove(id, out var waiter))
                    {
                        continue;
                    }

                    try
                    {
                        var resultCount = 0;
                        var errorCount = 0;
                        var idCount = 0;
                        foreach (var property in response.EnumerateObject())
                        {
                            if (property.NameEquals("id")) idCount++;
                            else if (property.NameEquals("result")) resultCount++;
                            else if (property.NameEquals("error")) errorCount++;
                        }
                        if (idCount != 1 || resultCount > 1 || errorCount > 1 || (resultCount > 0 && errorCount > 0))
                        {
                            waiter.TrySetException(new InvalidOperationException("MCP JSON-RPC error."));
                        }
                        else if (response.TryGetProperty("error", out var error))
                        {
                            waiter.TrySetException(new InvalidOperationException(ErrorMessage(error)));
                        }
                        else if (response.TryGetProperty("result", out var result) && result.ValueKind != JsonValueKind.Null)
                        {
                            waiter.TrySetResult(JsonSerializer.SerializeToNode(result));
                        }
                        else
                        {
                            waiter.TrySetException(new InvalidOperationException("MCP JSON-RPC error."));
                        }
                    }
                    catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or NotSupportedException)
                    {
                        waiter.TrySetException(new InvalidOperationException("MCP JSON-RPC error."));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (IOException)
        {
        }
        finally
        {
            _readerEnded = true;
            foreach (var waiter in _pending.Values)
            {
                waiter.TrySetException(new IOException("MCP server connection closed."));
            }
        }
    }

    private static string ErrorMessage(JsonElement error)
    {
        if (error.ValueKind == JsonValueKind.Object)
        {
            var messages = error.EnumerateObject().Where(property => property.NameEquals("message")).ToArray();
            if (messages.Length == 1 && messages[0].Value.ValueKind == JsonValueKind.String &&
                messages[0].Value.GetString() is { } text && !string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
        }
        return "MCP JSON-RPC error.";
    }

    private static async Task DrainAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (IOException)
        {
        }
    }
}
