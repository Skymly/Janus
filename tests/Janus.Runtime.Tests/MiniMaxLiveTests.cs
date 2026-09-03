using Janus.Runtime;

namespace Janus.Runtime.Tests;

/// <summary>
/// Live MiniMax checks. Local only: skipped unless the MiniMax env var is set. Never run in CI.
/// </summary>
public sealed class MiniMaxFactAttribute : FactAttribute
{
    public MiniMaxFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MiniMax"))
            && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MINIMAX")))
        {
            Skip = "Local MiniMax live test; not run in CI.";
        }
    }
}

public class MiniMaxLiveTests
{
    [MiniMaxFact]
    public void FactoryReadsMiniMaxEnvironment()
    {
        var settings = ChatClientFactory.Resolve(ProviderResolution.FromProcess(ProviderCatalog.Empty));
        Assert.NotNull(settings);
        Assert.False(string.IsNullOrWhiteSpace(settings.ApiKey));
        Assert.Equal(ChatClientFactory.MiniMaxModel, settings.Model);
        Assert.Equal(ChatClientFactory.MiniMaxBaseUrl, settings.BaseUrl);
    }

    [MiniMaxFact]
    public async Task MiniMaxCanWriteReadmeAfterApproval()
    {
        var settings = ChatClientFactory.Resolve(ProviderResolution.FromProcess(ProviderCatalog.Empty));
        Assert.NotNull(settings);

        var workspace = Path.Combine(Path.GetTempPath(), "janus-minimax-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "README.md"), "Janus 0.1 workspace" + Environment.NewLine);

        var approvals = new ApprovalGate();
        var engine = new CodingLiteTurnEngine(ChatClientFactory.CreateChatClient(settings), new CodingLiteMode());
        var request = new TurnRequest(
            "t-minimax",
            "turn-minimax",
            workspace,
            "Append the exact line janus-0.1 to README.md using the write tool. Do not ask questions.",
            new CodingLiteMode());

        var events = new List<RuntimeEvent>();
        var run = Task.Run(async () =>
        {
            await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
            {
                events.Add(ev);
                if (ev is ApprovalRequestedEvent requested)
                {
                    approvals.TryResolve(requested.ApprovalId, true);
                }
            }
        });

        var completed = await Task.WhenAny(run, Task.Delay(TimeSpan.FromMinutes(2)));
        Assert.True(completed == run, "MiniMax turn timed out.");
        await run;

        Assert.Contains(events, e => e is TurnCompletedEvent);
        Assert.Contains("janus-0.1", File.ReadAllText(Path.Combine(workspace, "README.md")));
    }
}
