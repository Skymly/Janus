using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostMcpResumeTests
{
    [Fact]
    public async Task ResumeSkipsDeadMcpBindingAndSessionStillStarts()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-dead-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        await File.WriteAllTextAsync(
            Path.Combine(data, "rollout.jsonl"),
            string.Join(Environment.NewLine,
            [
                """{"type":"ThreadCreated","threadId":"t1","title":"Demo","workspace":"ws","mode":"coding"}""",
                """{"type":"ThreadMcpAttached","threadId":"t1","title":"desk","command":"false","text":""}"""
            ]) + Environment.NewLine);

        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        Assert.NotNull(host.FindSession("t1"));
        Assert.True(host.TryStartTurn("t1", "hello", out var error), error);
    }
}
