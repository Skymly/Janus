using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Janus.Runtime;

public sealed class McpStdioClient : IMcpClient
{
    private readonly Process _process;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _reader;
    private readonly Task _drain;
    private int _nextId;
    private bool _initialized;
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

    public static McpStdioClient Start(string command, string? arguments, string serverName)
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
        if (!string.IsNullOrWhiteSpace(arguments))
        {
            start.Arguments = arguments;
        }

        var process = Process.Start(start)
            ?? throw new InvalidOperationException("Failed to start MCP server: " + command);
        return new McpStdioClient(serverName, process);
    }

    public async Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken)
    {
        var result = await SendAsync("tools/list", null, cancellationToken).ConfigureAwait(false);
        var tools = new List<McpTool>();
        if (result?["tools"] is JsonArray array)
        {
            foreach (var item in array)
            {
                var name = item?["name"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                tools.Add(new McpTool(name, item?["description"]?.GetValue<string>() ?? name));
            }
        }

        return tools;
    }

    public async Task<string> CallAsync(string name, string text, CancellationToken cancellationToken)
    {
        var result = await SendAsync(
            "tools/call",
            new JsonObject
            {
                ["name"] = name,
                ["arguments"] = new JsonObject { ["text"] = text ?? "" }
            },
            cancellationToken).ConfigureAwait(false);

        if (result?["content"] is JsonArray content)
        {
            var parts = new List<string>();
            foreach (var item in content)
            {
                var value = item?["text"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(value))
                {
                    parts.Add(value);
                }
            }

            if (parts.Count > 0)
            {
                return string.Join("", parts);
            }
        }

        return result?.ToJsonString() ?? "";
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

            await RpcLockedAsync(
                "initialize",
                new JsonObject
                {
                    ["protocolVersion"] = "2024-11-05",
                    ["capabilities"] = new JsonObject(),
                    ["clientInfo"] = new JsonObject { ["name"] = "janus", ["version"] = "0.31.0" }
                },
                cancellationToken).ConfigureAwait(false);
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

        await WriteAsync(message, cancellationToken).ConfigureAwait(false);
        try
        {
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

        await _process.StandardInput.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
        await _process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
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

                JsonNode? node;
                try
                {
                    node = JsonNode.Parse(line);
                }
                catch (Exception)
                {
                    continue;
                }

                if (node?["id"] is not JsonValue idValue || !idValue.TryGetValue(out int id))
                {
                    continue;
                }

                if (!_pending.TryRemove(id, out var waiter))
                {
                    continue;
                }

                if (node?["error"] is JsonNode error)
                {
                    var message = error["message"]?.GetValue<string>() ?? error.ToJsonString();
                    waiter.TrySetException(new InvalidOperationException(message));
                    continue;
                }

                waiter.TrySetResult(node?["result"]);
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
            foreach (var waiter in _pending.Values)
            {
                waiter.TrySetCanceled();
            }
        }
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
