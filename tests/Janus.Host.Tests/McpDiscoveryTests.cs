using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Janus.Tests.Shared;

namespace Janus.Host.Tests;

[Collection("MCP environment")]
public class McpDiscoveryTests
{
    [Fact]
    public async Task DiscoveryCanReadDuringSnapshotChangedCallback()
    {
        var root = Path.Combine(Path.GetTempPath(), "janus-mcp-callback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var host = new JanusHost(root, new ScriptedTurnEngine());
            var thread = host.CreateSession("Before", root);
            Task<bool>? query = null;
            var completedDuringCallback = false;
            host.SnapshotChanged += (_, _) =>
            {
                query = Task.Run(() => host.TryDiscoverSessionMcp(thread, out _, out _));
                completedDuringCallback = query.Wait(TimeSpan.FromSeconds(3));
            };
            Assert.True(host.SetSessionTitle(thread, "After", out var error), error);
            Assert.True(await query!.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(completedDuringCallback, "Discovery waited for the notification callback to release the Host gate.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task MissingSessionDefinitionRemainsPreferredOverFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "janus-mcp-missing-" + Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "customizations", "mcp");
        Directory.CreateDirectory(directory);
        var id = new string('a', 64);
        File.WriteAllText(Path.Combine(directory, "desk.json"), """{"command":"x"}""");
        File.WriteAllText(Path.Combine(root, "rollout.jsonl"), string.Join(Environment.NewLine,
        [
            JsonSerializer.Serialize(new { type = "ThreadCreated", threadId = "legacy", title = "Legacy", workspace = root, mode = "coding" }),
            JsonSerializer.Serialize(new { type = "ThreadMcpRegistered", threadId = "legacy", title = "desk", definitionId = id })
        ]) + Environment.NewLine);
        try
        {
            await using var host = new JanusHost(root, new ScriptedTurnEngine());
            Assert.True(host.TryDiscoverSessionMcp("legacy", out var discovery, out var error), error);
            var rows = discovery.Definitions.Where(d => d.Name == "desk").ToArray();
            Assert.Equal(2, rows.Length);
            Assert.Equal(McpDefinitionStatus.Missing, rows[0].Status);
            Assert.Equal(id, rows[0].Location);
            Assert.True(rows[0].IsPreferred);
            Assert.Equal(McpDefinitionStatus.Discovered, rows[1].Status);
            Assert.False(rows[1].IsPreferred);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task AllScopesAreVisibleAndDiscoveryNeverStartsOrListsClients()
    {
        var keys = new[] { "JANUS_MCP_COMMAND", "JANUS_MCP_ARGS", "JANUS_MCP_COMMAND_2", "JANUS_MCP_ARGS_2" };
        var root = Path.Combine(Path.GetTempPath(), "janus-mcp-scopes-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        Directory.CreateDirectory(Path.Combine(data, "customizations", "mcp"));
        Directory.CreateDirectory(Path.Combine(workspace, ".janus", "mcp"));
        var global = McpHangCommand.CreateWithArgList();
        var local = McpHangCommand.CreateWithArgList();
        var env = McpHangCommand.Create();
        var control = McpHangCommand.Create();
        var saved = Array.Empty<string?>();
        var gateHeld = false;
        Process? controlProcess = null;
        try
        {
            File.WriteAllText(Path.Combine(data, "customizations", "mcp", "env.json"),
                JsonSerializer.Serialize(new { command = global.Command, args = global.ArgList }));
            File.WriteAllText(Path.Combine(workspace, ".janus", "mcp", "env.json"),
                JsonSerializer.Serialize(new { command = local.Command, args = local.ArgList }));
            File.Copy(Path.Combine(data, "customizations", "mcp", "env.json"), Path.Combine(data, "customizations", "mcp", "global-only.json"));
            File.Copy(Path.Combine(workspace, ".janus", "mcp", "env.json"), Path.Combine(workspace, ".janus", "mcp", "workspace-only.json"));
            await McpTestEnv.Gate.WaitAsync();
            gateHeld = true;
            saved = keys.Select(Environment.GetEnvironmentVariable).ToArray();
            Environment.SetEnvironmentVariable(keys[0], env.Command);
            Environment.SetEnvironmentVariable(keys[1], env.Args);
            Environment.SetEnvironmentVariable(keys[2], env.Command);
            Environment.SetEnvironmentVariable(keys[3], env.Args);
            var starts = 0;
            var spy = new SpyClient("env");
            string thread;
            await using (var host = new JanusHost(data, new ScriptedTurnEngine(), null, (_, _, _) => { starts++; return spy; }))
            {
                thread = host.CreateSession("Scopes", workspace);
                Assert.True(host.AttachSessionMcp(thread, "env", "dummy", "dummy", out var error), error);
                var binding = Assert.Single(host.FindSession(thread)!.McpBindings);
                Assert.True(host.TryDiscoverSessionMcp(thread, out var discovery, out error), error);
                Assert.Contains(discovery.Definitions, d => d.Name == "global-only" && d.Source == McpDefinitionSource.Global && d.IsPreferred);
                Assert.Contains(discovery.Definitions, d => d.Name == "workspace-only" && d.Source == McpDefinitionSource.Workspace && d.IsPreferred);
                var rows = discovery.Definitions.Where(d => d.Name == "env").ToArray();
                Assert.Equal(new[] { McpDefinitionSource.SessionOverride, McpDefinitionSource.Environment, McpDefinitionSource.Workspace, McpDefinitionSource.Global }, rows.Select(r => r.Source));
                Assert.Equal(new[] { McpDefinitionStatus.Pending, McpDefinitionStatus.Configured, McpDefinitionStatus.Discovered, McpDefinitionStatus.Discovered }, rows.Select(r => r.Status));
                Assert.Equal(binding.DefinitionId, rows[0].Location);
                Assert.True(rows[0].IsPreferred);
                Assert.All(rows.Skip(1), row => Assert.False(row.IsPreferred));
                var env2 = Assert.Single(discovery.Definitions, d => d.Name == "env2");
                Assert.Equal("JANUS_MCP_COMMAND_2", env2.Location);
                Assert.Equal(McpDefinitionStatus.Configured, env2.Status);
                Assert.Equal(0, starts);
                Assert.Equal(0, spy.Lists);
                Assert.True(host.SetSessionMcpTrust(thread, "env", binding.DefinitionId, true, out error), error);
                Assert.Equal(1, starts);
                for (var i = 0; i < 3; i++)
                {
                    Assert.True(host.TryDiscoverSessionMcp(thread, out discovery, out error), error);
                    Assert.Equal(McpDefinitionStatus.Trusted, discovery.Definitions.First(d => d.Name == "env").Status);
                }
                Assert.Equal(1, starts);
                Assert.Equal(0, spy.Lists);
                Assert.True(host.DetachSessionMcp(thread, "env", out error), error);
                Assert.True(host.TryDiscoverSessionMcp(thread, out discovery, out error), error);
                Assert.Equal(McpDefinitionSource.Environment, discovery.Definitions.First(d => d.Name == "env").Source);
                Assert.True(discovery.Definitions.First(d => d.Name == "env").IsPreferred);
                Assert.All(discovery.Definitions.Where(d => d.Name == "env" && d.Source < McpDefinitionSource.Environment), d => Assert.Equal(McpDefinitionStatus.Discovered, d.Status));
                Assert.True(host.AttachSessionMcp(thread, "env", "dummy", "reopen", out error), error);
                Assert.Equal(1, starts);
            }
            await using (var resumed = new JanusHost(data, new ScriptedTurnEngine(), null, (_, _, _) => { starts++; return spy; }))
            {
                Assert.True(resumed.TryDiscoverSessionMcp(thread, out var discovery, out var error), error);
                var restored = discovery.Definitions.First(d => d.Name == "env");
                Assert.Equal(McpDefinitionSource.SessionOverride, restored.Source);
                Assert.True(restored.Status is McpDefinitionStatus.Pending or McpDefinitionStatus.Missing);
                Assert.True(restored.IsPreferred);
                Assert.Equal(1, starts);
                Assert.Equal(0, spy.Lists);
            }

            await using (var real = new JanusHost(data, new ScriptedTurnEngine()))
            {
                Assert.True(real.TryDiscoverSessionMcp(thread, out _, out var error), error);
                Assert.True(real.DetachSessionMcp(thread, "env", out error), error);
                Assert.True(real.AttachSessionMcp(thread, "control", control.Command, control.Args, out error), error);
                var binding = Assert.Single(real.FindSession(thread)!.McpBindings);
                Assert.True(real.TryDiscoverSessionMcp(thread, out _, out error), error);
                Assert.True(real.SetSessionMcpTrust(thread, binding.Name, binding.DefinitionId, true, out error), error);
                controlProcess = McpHangCommand.Observe(await McpHangCommand.WaitForPidAsync(control.PidFile));
                Assert.False(controlProcess.HasExited, "The control MCP fixture exited during discovery.");
                Assert.True(real.TryDiscoverSessionMcp(thread, out _, out error), error);
                Assert.False(File.Exists(global.PidFile));
                Assert.False(File.Exists(local.PidFile));
                Assert.False(File.Exists(env.PidFile));
            }
            Assert.True(controlProcess.WaitForExit(TimeSpan.FromSeconds(2)), "The control MCP fixture survived Host disposal.");
        }
        finally
        {
            controlProcess?.Dispose();
            if (gateHeld)
            {
                for (var i = 0; i < saved.Length; i++) Environment.SetEnvironmentVariable(keys[i], saved[i]);
                McpTestEnv.Gate.Release();
            }
            foreach (var path in new[] { global.PidFile, local.PidFile, env.PidFile, control.PidFile }) File.Delete(path);
            await McpTestDirectory.DeleteAsync(root);
        }
    }

    [Fact]
    public async Task DiscoveryWorkspaceCleanupRetriesWindowsSharingViolation()
    {
        if (!OperatingSystem.IsWindows()) return;

        var root = Directory.CreateTempSubdirectory("janus-mcp-scopes-cleanup-").FullName;
        try
        {
            var workspace = Directory.CreateDirectory(Path.Combine(root, "workspace")).FullName;
            Task cleanup;
            using (File.Open(Path.Combine(workspace, "held.txt"), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
            {
                cleanup = McpTestDirectory.DeleteAsync(root);
                Assert.False(cleanup.IsCompleted);
            }

            await cleanup;
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InvalidDefinitionsAreIsolatedRedactedAndDoNotMutateState()
    {
        var root = Path.Combine(Path.GetTempPath(), "janus-mcp-invalid-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        var global = Path.Combine(data, "customizations", "mcp");
        var local = Path.Combine(workspace, ".janus", "mcp");
        Directory.CreateDirectory(global);
        Directory.CreateDirectory(local);
        try
        {
            File.WriteAllText(Path.Combine(global, "fallback.json"), """{"command":"LOWER-COMMAND"}""");
            File.WriteAllText(Path.Combine(local, "fallback.json"), """{"command":""}""");
            File.WriteAllText(Path.Combine(local, "valid.json"), """{"command":"PRIVATE-COMMAND","args":["PRIVATE-ARG"]}""");
            File.WriteAllText(Path.Combine(local, "broken.json"), """{"command":"SECRET-MARKER",}""");
            File.WriteAllText(Path.Combine(local, "args.json"), """{"command":"x","args":[null]}""");
            File.WriteAllText(Path.Combine(local, "nullargs.json"), """{"command":"x","args":null}""");
            File.WriteAllText(Path.Combine(local, "shape.json"), """{"command":"x","args":"x"}""");
            File.WriteAllText(Path.Combine(local, "unknown.json"), """{"command":"x","secret":"SECRET-MARKER"}""");
            File.WriteAllText(Path.Combine(local, "duplicate.json"), """{"command":"x","command":"y"}""");
            File.WriteAllText(Path.Combine(local, "large.json"), new string('x', 65537));
            File.WriteAllBytes(Path.Combine(local, "utf8.json"), [0xff, 0xfe]);
            File.WriteAllBytes(Path.Combine(local, "utf8-command.json"), [.. "{\"command\":\""u8, 0xff, .. "\"}"u8]);
            File.WriteAllText(Path.Combine(local, "surrogate.json"), """{"command":"\uD800"}""");
            File.WriteAllText(Path.Combine(local, "padded .json"), """{"command":"x"}""");
            File.WriteAllText(Path.Combine(local, "ignored.JSON"), """{"command":"x"}""");
            File.WriteAllText(Path.Combine(local, "bom.json"), """{"command":"x","args":[]}""", new System.Text.UTF8Encoding(true));
            await using var host = new JanusHost(data, new ScriptedTurnEngine());
            var thread = host.CreateSession("Invalid", workspace);
            var snapshot = JsonSerializer.Serialize(Codec.hostStateToDto(host.Snapshot));
            var rollout = File.ReadAllText(Path.Combine(data, "rollout.jsonl"));
            Assert.True(host.TryDiscoverSessionMcp(thread, out var result, out var error), error);
            Assert.Contains(result.Definitions, d => d.Name == "valid" && d.IsPreferred);
            Assert.Contains(result.Definitions, d => d.Name == "bom");
            Assert.Contains(result.Definitions, d => d.Name == "fallback" && d.Source == McpDefinitionSource.Global && d.IsPreferred);
            Assert.DoesNotContain(result.Definitions, d => d.Name == "ignored");
            foreach (var name in new[] { "fallback", "broken", "args", "nullargs", "shape", "unknown", "duplicate", "large", "utf8", "utf8-command", "surrogate", "padded " })
                Assert.Contains(result.Diagnostics, d => d.Source == McpDefinitionSource.Workspace && d.Location == ".janus/mcp/" + name + ".json");
            Assert.Contains(result.Diagnostics, d => d.Location.EndsWith("large.json") && d.Message.Contains("64 KiB"));
            Assert.Contains(result.Diagnostics, d => d.Location.EndsWith("surrogate.json") && d.Message.Contains("JSON"));
            Assert.Equal(snapshot, JsonSerializer.Serialize(Codec.hostStateToDto(host.Snapshot)));
            Assert.Equal(rollout, File.ReadAllText(Path.Combine(data, "rollout.jsonl")));
            var wire = AhpJson.Response(1, AhpMethods.Dispatch(host, "thread/mcp-discover", new JsonObject { ["threadId"] = thread }));
            foreach (var text in new[] { "SECRET-MARKER", "PRIVATE-COMMAND", "PRIVATE-ARG", "LOWER-COMMAND" })
            {
                Assert.DoesNotContain(text, wire);
                Assert.DoesNotContain(text, snapshot);
                Assert.DoesNotContain(text, rollout);
            }
            Assert.False(host.TryDiscoverSessionMcp("missing", out var empty, out error));
            Assert.Empty(empty.Definitions);
            Assert.Empty(empty.Diagnostics);
            Assert.Equal("Thread not found.", error);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task DirectoryLinkCannotEscapeWorkspace()
    {
        var root = Path.Combine(Path.GetTempPath(), "janus-mcp-link-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        var outside = Path.Combine(root, "outside");
        var link = Path.Combine(workspace, ".janus", "mcp");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "escape.json"), """{"command":"x"}""");
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe", Arguments = "/c mklink /J \"" + link + "\" \"" + outside + "\"",
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                })!;
                var stdout = process.StandardOutput.ReadToEnd();
                var stderr = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Assert.True(process.ExitCode == 0, stdout + stderr);
            }
            else Directory.CreateSymbolicLink(link, outside);
            await using var host = new JanusHost(data, new ScriptedTurnEngine());
            var thread = host.CreateSession("Link", workspace);
            Assert.True(host.TryDiscoverSessionMcp(thread, out var result, out var error), error);
            Assert.DoesNotContain(result.Definitions, d => d.Name == "escape");
            Assert.Contains(result.Diagnostics, d => d.Source == McpDefinitionSource.Workspace && d.Location == ".janus/mcp");
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task DiscoveryReportsWorkspacePrecedenceAndRefreshes()
    {
        var root = Path.Combine(Path.GetTempPath(), "janus-mcp-discovery-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        var next = Path.Combine(root, "next");
        Directory.CreateDirectory(Path.Combine(data, "customizations", "mcp"));
        Directory.CreateDirectory(Path.Combine(workspace, ".janus", "mcp"));
        Directory.CreateDirectory(next);
        try
        {
            File.WriteAllText(Path.Combine(data, "customizations", "mcp", "desk.json"), """{"command":"global"}""");
            File.WriteAllText(Path.Combine(workspace, ".janus", "mcp", "desk.json"), """{"command":"workspace"}""");
            File.WriteAllText(Path.Combine(workspace, ".janus", "mcp", "only.json"), """{"command":"workspace"}""");
            await using var host = new JanusHost(data, new ScriptedTurnEngine());
            var thread = host.CreateSession("Discovery", workspace);

            JsonNode Query(string id) => JsonSerializer.SerializeToNode(
                AhpMethods.Dispatch(host, "thread/mcp-discover", new JsonObject { ["threadId"] = id }),
                AhpJson.Options)!;

            var first = Query(thread);
            Assert.True(first["ok"]!.GetValue<bool>());
            var definitions = first["discovery"]!["definitions"]!.AsArray();
            var desk = definitions.Where(d => d!["name"]!.GetValue<string>() == "desk").ToArray();
            Assert.Equal(2, desk.Length);
            Assert.Equal("Workspace", desk[0]!["source"]!.GetValue<string>());
            Assert.Equal(".janus/mcp/desk.json", desk[0]!["location"]!.GetValue<string>());
            Assert.Equal("Discovered", desk[0]!["status"]!.GetValue<string>());
            Assert.True(desk[0]!["isPreferred"]!.GetValue<bool>());
            Assert.Equal("Global", desk[1]!["source"]!.GetValue<string>());
            Assert.Equal("customizations/mcp/desk.json", desk[1]!["location"]!.GetValue<string>());
            Assert.False(desk[1]!["isPreferred"]!.GetValue<bool>());
            Assert.Contains(definitions, d => d!["name"]!.GetValue<string>() == "only");

            Assert.True(host.SetSessionWorkspace(thread, next, out var error), error);
            var second = Query(thread)["discovery"]!["definitions"]!.AsArray();
            Assert.DoesNotContain(second, d => d!["name"]!.GetValue<string>() == "only");
            Assert.True(Assert.Single(second, d => d!["name"]!.GetValue<string>() == "desk")!["isPreferred"]!.GetValue<bool>());
            File.Delete(Path.Combine(data, "customizations", "mcp", "desk.json"));
            Assert.DoesNotContain(Query(thread)["discovery"]!["definitions"]!.AsArray(), d => d!["name"]!.GetValue<string>() == "desk");
            Assert.False(Query("missing")["ok"]!.GetValue<bool>());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private sealed class SpyClient(string name) : IMcpClient
    {
        public string ServerName => name;
        public int Lists { get; private set; }
        public Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken)
        {
            Lists++;
            return Task.FromResult<IReadOnlyList<McpTool>>([]);
        }
        public Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken) => Task.FromResult("");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
