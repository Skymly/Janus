using System.Text.Json.Nodes;
using Janus.Ahp;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Protocols.Acp.Tests;

public class PromptWaiterTests
{
    [Fact]
    public async Task AfterHostCommandCompletesFirstUnboundOnlyForDropQueue()
    {
        string? completed = null;
        await PromptWaiter.AfterHostCommand(
            AcpInbound.SessionDropQueue,
            new JsonObject { ["sessionId"] = "s1" },
            id =>
            {
                completed = id;
                return Task.CompletedTask;
            });
        Assert.Equal("s1", completed);

        completed = null;
        await PromptWaiter.AfterHostCommand(
            AcpInbound.SessionClearQueue,
            new JsonObject { ["sessionId"] = "s1" },
            id =>
            {
                completed = id;
                return Task.CompletedTask;
            });
        Assert.Null(completed);

        await PromptWaiter.AfterHostCommand(
            AcpInbound.SessionDropQueue,
            new JsonObject(),
            id =>
            {
                completed = id;
                return Task.CompletedTask;
            });
        Assert.Null(completed);
    }

    [Fact]
    public async Task AfterActionCompletesAllUnboundOnlyForPromptCleared()
    {
        string? completed = null;
        await PromptWaiter.AfterAction(
            AhpAction.NewSessionPromptCleared("s1"),
            id =>
            {
                completed = id;
                return Task.CompletedTask;
            });
        Assert.Equal("s1", completed);

        completed = null;
        await PromptWaiter.AfterAction(
            AhpAction.NewSessionPromptConsumed("s1"),
            id =>
            {
                completed = id;
                return Task.CompletedTask;
            });
        Assert.Null(completed);
    }
}
