using System.Text.Json.Nodes;

namespace Janus.Protocols.Acp.Tests;

public class SessionHostCommandTests
{
    [Fact]
    public void HandlesOnlyHostCommands()
    {
        Assert.True(SessionHostCommand.Handles(AcpInbound.SessionSetCwd));
        Assert.True(SessionHostCommand.Handles(AcpInbound.SessionCompact));
        Assert.True(SessionHostCommand.Handles(AcpInbound.SessionForgetGrant));
        Assert.True(SessionHostCommand.Handles(AcpInbound.SessionRetry));
        Assert.True(SessionHostCommand.Handles(AcpInbound.SessionSetTitle));
        Assert.True(SessionHostCommand.Handles(AcpInbound.SessionClose));
        Assert.True(SessionHostCommand.Handles(AcpInbound.SessionRollback));
        Assert.False(SessionHostCommand.Handles(AcpInbound.SessionNew));
        Assert.False(SessionHostCommand.Handles(AcpInbound.Initialize));
        Assert.False(SessionHostCommand.Handles(AcpInbound.SessionFork));
    }

    [Fact]
    public void RunRequiresSessionId()
    {
        var outcome = SessionHostCommand.Run(null!, AcpInbound.SessionCompact, new JsonObject());
        Assert.False(outcome.Ok);
        Assert.Equal(JsonRpcNdjson.InvalidParams, outcome.Code);
        Assert.Equal("sessionId is required.", outcome.Error);
    }
}
