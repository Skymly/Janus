using Janus.Ahp;
using Janus.Runtime;

namespace Janus.Host;

internal static class ThreadMcp
{
    public static void Rehydrate(Session session, TurnDirector turns)
    {
        foreach (var thread in session.Threads)
        {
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
                    turns.AttachMcp(thread.Id, client);
                }
            }
        }
    }
}
