using Janus.Ahp;
using Janus.Host;

namespace Janus.Host.Tests;

internal static class HostTurns
{
    public static bool HasWrite(IAhpClient client, string threadId) => HasKind(client, threadId, "Write");

    public static bool HasCommand(IAhpClient client, string threadId) => HasKind(client, threadId, "RunCommand");

    public static string FindWrite(IAhpClient client, string threadId) => FindKind(client, threadId, "Write");

    public static string FindCommand(IAhpClient client, string threadId) => FindKind(client, threadId, "RunCommand");

    public static bool HasKind(IAhpClient client, string threadId, string kindPart)
    {
        var turn = client.FindActiveTurn(threadId);
        if (turn is null)
        {
            return false;
        }

        foreach (var item in turn.Items)
        {
            var approval = Codec.tryApproval(item);
            if (approval != null)
            {
                var (_, kind, _) = approval.Value;
                if (kind.Contains(kindPart, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static string FindKind(IAhpClient client, string threadId, string kindPart)
    {
        var turn = client.FindActiveTurn(threadId) ?? throw new InvalidOperationException("No active turn.");
        foreach (var item in turn.Items)
        {
            var approval = Codec.tryApproval(item);
            if (approval != null)
            {
                var (approvalId, kind, _) = approval.Value;
                if (kind.Contains(kindPart, StringComparison.OrdinalIgnoreCase))
                {
                    return approvalId;
                }
            }
        }

        throw new InvalidOperationException(kindPart);
    }

    public static async Task WaitFor(Func<bool> condition)
    {
        var start = DateTime.UtcNow;
        while (!condition())
        {
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(8))
            {
                throw new TimeoutException("Condition not met.");
            }

            await Task.Delay(30);
        }
    }
}
