namespace Janus.Protocols.Acp.Tests;

public class AcpMethodsTests
{
    [Fact]
    public void InboundTableKeepsProtocolV1AndInitializeFirst()
    {
        Assert.Equal(1, AcpMethods.ProtocolVersion);
        Assert.Equal(
            ["initialize", "session/new", "session/load", "session/prompt", "session/cancel", "session/close", "session/resume", "session/fork", "session/list", "session/rollback", "session/set_title", "session/set_cwd", "session/compact", "session/forget_grant", "session/retry", "session/steer", "session/stop", "session/clear_queue", "session/drop_queue", "session/detach_mcp", "session/clear_mcp", "session/attach_mcp"],
            AcpMethods.InboundNames);
        Assert.True(AcpMethods.TryMatch("initialize", out var initialize));
        Assert.False(AcpMethods.RequiresInitialize(initialize));
        Assert.True(AcpMethods.TryMatch("session/new", out var sessionNew));
        Assert.True(AcpMethods.RequiresInitialize(sessionNew));
        Assert.True(AcpMethods.TryMatch("session/prompt", out var prompt));
        Assert.True(AcpMethods.RequiresInitialize(prompt));
        Assert.True(AcpMethods.TryMatch("session/load", out var load));
        Assert.True(AcpMethods.RequiresInitialize(load));
        Assert.True(AcpMethods.TryMatch("session/cancel", out var cancel));
        Assert.True(AcpMethods.RequiresInitialize(cancel));
        Assert.True(AcpMethods.TryMatch("session/close", out var close));
        Assert.True(AcpMethods.RequiresInitialize(close));
        Assert.True(AcpMethods.TryMatch("session/resume", out var resume));
        Assert.True(AcpMethods.RequiresInitialize(resume));
        Assert.True(AcpMethods.TryMatch("session/fork", out var fork));
        Assert.True(AcpMethods.RequiresInitialize(fork));
        Assert.True(AcpMethods.TryMatch("session/list", out var list));
        Assert.True(AcpMethods.RequiresInitialize(list));
        Assert.True(AcpMethods.TryMatch("session/rollback", out var rollback));
        Assert.True(AcpMethods.RequiresInitialize(rollback));
        Assert.True(AcpMethods.TryMatch("session/set_title", out var setTitle));
        Assert.True(AcpMethods.RequiresInitialize(setTitle));
        Assert.True(AcpMethods.TryMatch("session/set_cwd", out var setCwd));
        Assert.True(AcpMethods.RequiresInitialize(setCwd));
        Assert.True(AcpMethods.TryMatch("session/compact", out var compact));
        Assert.True(AcpMethods.RequiresInitialize(compact));
        Assert.True(AcpMethods.TryMatch("session/forget_grant", out var forgetGrant));
        Assert.True(AcpMethods.RequiresInitialize(forgetGrant));
        Assert.True(AcpMethods.TryMatch("session/retry", out var retry));
        Assert.True(AcpMethods.RequiresInitialize(retry));
        Assert.True(AcpMethods.TryMatch("session/steer", out var steer));
        Assert.True(AcpMethods.RequiresInitialize(steer));
        Assert.True(AcpMethods.TryMatch("session/stop", out var stop));
        Assert.True(AcpMethods.RequiresInitialize(stop));
        Assert.True(AcpMethods.TryMatch("session/clear_queue", out var clearQueue));
        Assert.True(AcpMethods.RequiresInitialize(clearQueue));
        Assert.True(AcpMethods.TryMatch("session/drop_queue", out var dropQueue));
        Assert.True(AcpMethods.RequiresInitialize(dropQueue));
        Assert.True(AcpMethods.TryMatch("session/detach_mcp", out var detachMcp));
        Assert.True(AcpMethods.RequiresInitialize(detachMcp));
        Assert.True(AcpMethods.TryMatch("session/clear_mcp", out var clearMcp));
        Assert.True(AcpMethods.RequiresInitialize(clearMcp));
        Assert.True(AcpMethods.TryMatch("session/attach_mcp", out var attachMcp));
        Assert.True(AcpMethods.RequiresInitialize(attachMcp));

        var capabilities = SessionInbound.Capabilities();
        Assert.NotNull(capabilities["resume"]);
        Assert.NotNull(capabilities["fork"]);
        Assert.NotNull(capabilities["list"]);
        Assert.NotNull(capabilities["rollback"]);
        Assert.NotNull(capabilities["setTitle"]);
        Assert.NotNull(capabilities["setCwd"]);
        Assert.NotNull(capabilities["compact"]);
        Assert.NotNull(capabilities["forgetGrant"]);
        Assert.NotNull(capabilities["retry"]);
        Assert.NotNull(capabilities["steer"]);
        Assert.NotNull(capabilities["stop"]);
        Assert.NotNull(capabilities["clearQueue"]);
        Assert.NotNull(capabilities["dropQueue"]);
        Assert.NotNull(capabilities["detachMcp"]);
        Assert.NotNull(capabilities["clearMcp"]);
        Assert.NotNull(capabilities["attachMcp"]);
        Assert.NotNull(capabilities["close"]);
        Assert.NotNull(capabilities["title"]);
        Assert.Equal(18, capabilities.Count);
        Assert.False(AcpMethods.TryMatch("session/set_mode", out _));
        Assert.False(AcpMethods.TryMatch("session/update", out _));
        Assert.False(AcpMethods.TryMatch("session/request_permission", out _));
    }
}
