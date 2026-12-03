using Janus.Host;

namespace Janus.Host.Tests;

public class AhpMethodsTests
{
    [Fact]
    public void HostMethodTableIsTheSingleAhpControlSurface()
    {
        Assert.Equal("janus-ahp/1", AhpJson.ProtocolVersion);
        Assert.Equal(
            [
                AhpMethods.ThreadCreate,
                AhpMethods.TurnStart,
                AhpMethods.TurnQueue,
                AhpMethods.TurnQueueClear,
                AhpMethods.TurnQueueDrop,
                AhpMethods.TurnSteer,
                AhpMethods.TurnInterrupt,
                AhpMethods.TurnStop,
                AhpMethods.ApprovalResolve,
                AhpMethods.ThreadFork,
                AhpMethods.ThreadRollback,
                AhpMethods.ThreadSetTitle,
                AhpMethods.ThreadSetModel,
                AhpMethods.ThreadSetWorkMode,
                AhpMethods.ThreadSetApprovalPolicy,
                AhpMethods.ModelList,
                AhpMethods.ModelSetRoute,
                AhpMethods.ThreadSetModelOptions,
                AhpMethods.ThreadSetPinned,
                AhpMethods.ThreadSetArchived,
                AhpMethods.ThreadSetWorkspace,
                AhpMethods.ThreadDelete,
                AhpMethods.ThreadCompact,
                AhpMethods.ThreadMcpAttach,
                AhpMethods.ThreadMcpClear,
                AhpMethods.ThreadMcpDetach,
                AhpMethods.ThreadGrantForget
            ],
            AhpMethods.HostMethodNames);
        Assert.DoesNotContain(AhpMethods.Initialize, AhpMethods.HostMethodNames);
        Assert.DoesNotContain(AhpMethods.Subscribe, AhpMethods.HostMethodNames);
        var unknown = Assert.IsType<OkResult>(AhpMethods.Dispatch(null!, "nope", null));
        Assert.False(unknown.Ok);
        Assert.Contains("Unknown method", unknown.Error);
    }
}
