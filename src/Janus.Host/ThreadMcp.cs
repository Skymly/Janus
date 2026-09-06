using Janus.Ahp;
using Janus.Runtime;

namespace Janus.Host;

internal static class ThreadMcp
{
    public static void Rehydrate(Session session, TurnDirector turns)
    {
        foreach (var thread in session.Threads)
        {
            Rehydrate(thread, turns);
        }
    }

    public static void Rehydrate(Janus.Ahp.Thread thread, TurnDirector turns)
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

        foreach (var client in replaced)
        {
            client.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
