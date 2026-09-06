using Janus.Ahp;
using Janus.Runtime;

namespace Janus.Host;

internal static class ThreadMcp
{
    public static IReadOnlyList<IMcpClient> Rehydrate(Session session, TurnDirector turns)
    {
        var replaced = new List<IMcpClient>();
        foreach (var thread in session.Threads)
        {
            replaced.AddRange(Rehydrate(thread, turns));
        }

        return replaced;
    }

    public static IReadOnlyList<IMcpClient> Rehydrate(Janus.Ahp.Thread thread, TurnDirector turns)
    {
        var replaced = new List<IMcpClient>();
        foreach (var binding in thread.McpBindings)
        {
            if (string.IsNullOrWhiteSpace(binding.Command))
            {
                continue;
            }

            var client = ChatClientFactory.TryCreateClient(
                binding.Command,
                string.IsNullOrWhiteSpace(binding.Args) ? null : binding.Args,
                binding.Name);
            if (client is not null)
            {
                replaced.AddRange(turns.AttachReplacing(thread.Id, client));
            }
        }

        return replaced;
    }
}
