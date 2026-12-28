using Janus.Host;
using Janus.Runtime;
using System.Text.Json.Nodes;

namespace Janus.Host.Tests;

public class AhpMethodsTests
{
    [Fact]
    public async Task McpReconcileRejectsMalformedDeclarationsBeforeMutation()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-mcp-reconcile-method-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try
        {
            await using var host = new JanusHost(data, new ScriptedTurnEngine());
            var thread = host.CreateSession("MCP", data);
            Assert.True(host.AttachSessionMcp(thread, "existing", "echo", "", out var error), error);
            var binding = Assert.Single(host.FindSession(thread)!.McpBindings);
            Assert.True(host.SetSessionMcpTrust(thread, binding.Name, binding.DefinitionId, true, out error), error);
            var malformed = new[]
            {
                "{}", """{"declarations":null}""", """{"declarations":{}}""",
                """{"declarations":[null]}""",
                """{"declarations":[{"name":"new","command":"echo","arguments":""},{"name":"bad","command":"","arguments":""}]}""",
                """{"declarations":[{"name":"new","command":"echo"}]}""",
                """{"declarations":[{"name":"new","command":"echo","arguments":42}]}"""
            };
            foreach (var raw in malformed)
            {
                var args = JsonNode.Parse(raw)!.AsObject();
                args["threadId"] = thread;
                var result = Assert.IsType<OkResult>(AhpMethods.Dispatch(host, AhpMethods.SessionMcpReconcile, args));
                Assert.False(result.Ok);
                Assert.Equal("Invalid MCP declarations.", result.Error);
                var unchanged = Assert.Single(host.FindSession(thread)!.McpBindings);
                Assert.Equal(binding.DefinitionId, unchanged.DefinitionId);
                Assert.Equal(Janus.Ahp.McpTrust.Trusted, unchanged.Trust);
            }
        }
        finally
        {
            Directory.Delete(data, true);
        }
    }

    [Fact]
    public async Task McpTrustRequiresExplicitBooleanAndCurrentDefinition()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-mcp-method-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try
        {
            await using var host = new JanusHost(data, new ScriptedTurnEngine());
            var threadId = host.CreateSession("MCP", data);
            Assert.True(host.AttachSessionMcp(threadId, "desk", "echo", "sensitive", out var error), error);
            var id = Assert.Single(host.FindSession(threadId)!.McpBindings).DefinitionId;
            var args = new JsonObject { ["threadId"] = threadId, ["name"] = "desk", ["definitionId"] = id };
            Assert.False(Assert.IsType<OkResult>(AhpMethods.Dispatch(host, AhpMethods.SessionMcpSetTrust, args)).Ok);
            args["trusted"] = "true";
            Assert.False(Assert.IsType<OkResult>(AhpMethods.Dispatch(host, AhpMethods.SessionMcpSetTrust, args)).Ok);
            args["trusted"] = true;
            Assert.True(Assert.IsType<OkResult>(AhpMethods.Dispatch(host, AhpMethods.SessionMcpSetTrust, args)).Ok);
            Assert.False(host.TryDescribeSessionMcp(threadId, "desk", "stale", out _, out _));
        }
        finally
        {
            Directory.Delete(data, true);
        }
    }

    [Fact]
    public void HostMethodTableIsTheSingleAhpControlSurface()
    {
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);
        Assert.Equal(
            [
                AhpMethods.SessionCreate,
                AhpMethods.WorkspaceReview,
                AhpMethods.FrameRead,
                AhpMethods.TurnRecover,
                AhpMethods.TurnStart,
                AhpMethods.TurnPrompt,
                AhpMethods.TurnQueue,
                AhpMethods.TurnQueueClear,
                AhpMethods.TurnQueueDrop,
                AhpMethods.TurnSteer,
                AhpMethods.TurnInterrupt,
                AhpMethods.TurnStop,
                AhpMethods.ApprovalResolve,
                AhpMethods.SessionFork,
                AhpMethods.SessionRollback,
                AhpMethods.SessionSetTitle,
                AhpMethods.SessionSetModel,
                AhpMethods.SessionSwitchMode,
                AhpMethods.SessionSetWorkMode,
                AhpMethods.SessionSetApprovalPolicy,
                AhpMethods.ModelList,
                AhpMethods.ModelSetRoute,
                AhpMethods.SessionSetModelOptions,
                AhpMethods.SessionSetPinned,
                AhpMethods.SessionSetArchived,
                AhpMethods.SessionSetWorkspace,
                AhpMethods.SessionDelete,
                AhpMethods.SessionClose,
                AhpMethods.SessionCompact,
                AhpMethods.SessionMcpAttach,
                AhpMethods.SessionMcpReconcile,
                AhpMethods.SessionMcpDescribe,
                AhpMethods.SessionMcpDiscover,
                AhpMethods.McpDefinitionDescribe,
                AhpMethods.McpDefinitionSetTrust,
                AhpMethods.McpDefinitionSetEnabled,
                AhpMethods.McpSetOverride,
                AhpMethods.CustomizationsReload,
                AhpMethods.CustomizationsKnowledge,
                AhpMethods.CustomizationsPlugins,
                AhpMethods.PluginInstall,
                AhpMethods.PluginSetEnabled,
                AhpMethods.HookDescribe,
                AhpMethods.HookSetTrust,
                AhpMethods.HookSetOverride,
                AhpMethods.HookCredentialSave,
                AhpMethods.HookCredentialForget,
                AhpMethods.CustomizationsDirectory,
                AhpMethods.McpCredentialSave,
                AhpMethods.McpCredentialForget,
                AhpMethods.SessionMcpSetTrust,
                AhpMethods.SessionMcpClear,
                AhpMethods.SessionMcpDetach,
                AhpMethods.SessionGrantForget
            ],
            AhpMethods.HostMethodNames);
        Assert.DoesNotContain(AhpMethods.Initialize, AhpMethods.HostMethodNames);
        Assert.DoesNotContain(AhpMethods.Subscribe, AhpMethods.HostMethodNames);
        var unknown = Assert.IsType<OkResult>(AhpMethods.Dispatch(null!, "nope", null));
        Assert.False(unknown.Ok);
        Assert.Contains("Unknown method", unknown.Error);
    }
}
