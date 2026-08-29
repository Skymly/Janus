using Janus.Host;
using Janus.Protocols.Acp;

namespace Janus.Host.Tests;

internal static class HostExternal
{
    public static void ClearPrompts()
    {
        while (LoopbackAcp.PromptTexts.TryDequeue(out _))
        {
        }
    }

    public static string LastPrompt()
    {
        string? last = null;
        while (LoopbackAcp.PromptTexts.TryDequeue(out var prompt))
        {
            last = prompt;
        }

        return last ?? throw new InvalidOperationException("no loopback prompt");
    }

    public static async Task RunTurn(JanusHost host, string threadId, string text)
    {
        Assert.True(host.TryStartTurn(threadId, text, out _));
        await DrainTurn(host, threadId);
    }

    public static async Task DrainTurn(JanusHost host, string threadId)
    {
        await HostTurns.WaitFor(() => HostTurns.HasCommand(host, threadId) || host.FindActiveTurn(threadId) is null);
        if (HostTurns.HasCommand(host, threadId))
        {
            Assert.True(host.ResolveApproval(threadId, HostTurns.FindCommand(host, threadId), true));
        }

        await HostTurns.WaitFor(() => host.FindActiveTurn(threadId) is null);
    }
}
