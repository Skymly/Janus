using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public class CodingLiteTurnEngineTests
{
    [Fact]
    public async Task WriteToolRequestsApprovalBeforeWaiting()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-coding-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var approvals = new ApprovalGate();
        var engine = new CodingLiteTurnEngine(new WriteThenDoneChatClient());
        var request = new TurnRequest("t1", "turn1", workspace, "write readme", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        var run = Task.Run(async () =>
        {
            await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
            {
                events.Add(ev);
            }
        });

        await WaitFor(() => events.OfType<ApprovalRequestedEvent>().Any(e => e.Kind == ApprovalKind.WriteFile));
        var approval = events.OfType<ApprovalRequestedEvent>().First(e => e.Kind == ApprovalKind.WriteFile);
        Assert.True(approvals.TryResolve(approval.ApprovalId, true));
        await run;

        Assert.Contains(events, e => e is FileChangeEvent file && file.Status == "Applied");
        Assert.Contains(events, e => e is TurnCompletedEvent);
        Assert.Contains("janus-0.1", File.ReadAllText(Path.Combine(workspace, "README.md")));
    }

    [Fact]
    public async Task ConsumesSteerBetweenModelSamples()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-coding-steer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var approvals = new ApprovalGate();
        var mailbox = new SteerMailbox();
        var engine = new CodingLiteTurnEngine(new WriteThenDoneChatClient());
        var request = new TurnRequest("t1", "turn1", workspace, "write readme", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        var run = Task.Run(async () =>
        {
            await foreach (var ev in engine.RunAsync(request, approvals, mailbox, CancellationToken.None))
            {
                events.Add(ev);
            }
        });

        await WaitFor(() => events.OfType<ApprovalRequestedEvent>().Any(e => e.Kind == ApprovalKind.WriteFile));
        mailbox.Post("please mention STEER-TOKEN");
        var approval = events.OfType<ApprovalRequestedEvent>().First(e => e.Kind == ApprovalKind.WriteFile);
        Assert.True(approvals.TryResolve(approval.ApprovalId, true));
        await run;

        Assert.Contains(events, e => e is AgentMessageEvent message && message.Text.Contains("STEER-TOKEN"));
    }


    [Fact]
    public async Task GrantedWriteDoesNotRequestApproval()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-coding-grant-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.WriteFile);
        var engine = new CodingLiteTurnEngine(new WriteThenDoneChatClient());
        var request = new TurnRequest("t1", "turn1", workspace, "write readme", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        Assert.DoesNotContain(events, ev => ev is ApprovalRequestedEvent);
        Assert.Contains(events, e => e is FileChangeEvent file && file.Status == "Applied");
        Assert.Contains("janus-0.1", File.ReadAllText(Path.Combine(workspace, "README.md")));
    }
    private static async Task WaitFor(Func<bool> condition)
    {
        var start = DateTime.UtcNow;
        while (!condition())
        {
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(8))
            {
                throw new TimeoutException("Condition not met.");
            }

            await Task.Delay(20);
        }
    }

    private sealed class WriteThenDoneChatClient : IChatClient
    {
        public ChatClientMetadata Metadata { get; } = new("scripted");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, Collect(messages, options).ToList())]));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var content in Collect(messages, options))
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }

        private static IEnumerable<AIContent> Collect(IEnumerable<ChatMessage> messages, ChatOptions? options)
        {
            var steered = messages
                .Where(message => message.Role == ChatRole.User)
                .Select(message => message.Text)
                .FirstOrDefault(text => text.Contains("STEER-TOKEN", StringComparison.Ordinal));
            if (steered is not null)
            {
                yield return new TextContent("Heard " + steered);
                yield break;
            }

            if (messages.Any(message => message.Role == ChatRole.Tool))
            {
                yield return new TextContent("Wrote README.md");
                yield break;
            }

            var name = options?.Tools?
                .OfType<AIFunction>()
                .Select(tool => tool.Name)
                .FirstOrDefault(n => n.Contains("Write", StringComparison.OrdinalIgnoreCase))
                ?? "WriteFileAsync";

            yield return new FunctionCallContent(
                "call-write",
                name,
                new Dictionary<string, object?>
                {
                    ["path"] = "README.md",
                    ["contents"] = "janus-0.1\n"
                });
        }
    }
}
