using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public class ContextAndPatchTests
{
    [Fact]
    public void NumericCredentialCopiesAreHidden()
    {
        foreach (var sample in new[] { """{"token":74351,"other":[74351]}""", """{"token":"74351","copy":74351}""",
            """{"secret":{"nested":74351},"copy":"value-74351"}""" })
            Assert.Equal("[redacted]", McpCallProjection.SanitizeOutput(sample));
    }

    [Fact]
    public void ShorterLaunchReplacesPreviousArguments()
    {
        var result = VerificationReply.KeepHandoff("启动：dotnet run", "启动：dotnet run --project stale\n保留说明");
        Assert.DoesNotContain("stale", result);
        Assert.Contains("保留说明", result);
        Assert.Contains("dotnet run", result);
    }

    [Fact]
    public void TrimChargesOneSnapshotAndReportsIrreducibleBudget()
    {
        var prompt = new ChatMessage(ChatRole.User, "request");
        var state = new TurnContextRetention("target", ["steer"], ["rule"], "state", "anchor");
        var snapshot = new ChatMessage(ChatRole.System, state.Render());
        var budget = LoopCompaction.EstimateMessages([snapshot, prompt]);
        var history = new List<ChatMessage> { new(ChatRole.User, new string('x', 800)), new(ChatRole.Assistant, "recent"), prompt };
        var plan = LoopCompaction.PlanTrim(history, prompt, budget, retention: state)!;
        Assert.Equal(budget, LoopCompaction.EstimateMessages(plan.Kept));
        Assert.False(plan.ExceedsBudget);
        var over = LoopCompaction.PlanTrim([snapshot, ..history], prompt, budget - 1, retention: state)!;
        Assert.True(over.ExceedsBudget);
        Assert.True(LoopCompaction.IsTrimNotice(over.Summary));
    }

    [Fact]
    public void HandoffAfterAtomicTrimKeepsOnlyTheCurrentDurableState()
    {
        var prompt=new ChatMessage(ChatRole.User,"deliver");
        var old=new TurnContextRetention("deliver",["prior"]);
        var current=old with { UnresolvedSteers=["prior","new constraint"] };
        var plan=LoopCompaction.BuildHandoffPlan([
            new(ChatRole.System,old.Render()),prompt,new(ChatRole.Assistant,"progress"),
            new(ChatRole.Assistant,[new FunctionCallContent("recent","ReadFile")]),
            new(ChatRole.Tool,[new FunctionResultContent("recent","read result")])],prompt,1,retention:current)!;
        var messages=LoopCompaction.ApplyHandoffSummary(plan,"Progress\n\n"+current.Render());
        var text=string.Join("\n",messages.Select(m=>m.Text));
        Assert.Equal(2,text.Split("[Durable Turn State]").Length);
        Assert.Contains("new constraint",text);
        Assert.Contains("Progress",text);
        Assert.Contains(prompt,messages);
    }

    [Fact]
    public void HandoffKeepsNewestCompleteBatch()
    {
        var prompt = new ChatMessage(ChatRole.User, "request");
        var history = Enumerable.Range(0, 30).Select(i => new ChatMessage(ChatRole.Assistant, $"old-{i:D2}" + new string('x', 1100))).ToList();
        foreach (var id in new[] { "failed", "protected" })
        {
            history.Add(new(ChatRole.Assistant, [new FunctionCallContent(id, "tool_" + id)]));
            history.Add(new(ChatRole.Tool, [new FunctionResultContent(id, "result_" + id)]));
        }
        history.Add(prompt);
        var plan = LoopCompaction.BuildHandoffPlan(history, prompt, 1)!;
        var source = string.Join("\n", plan.SummaryRequest.Select(m => m.Text));
        Assert.DoesNotContain("old-00", source);
        Assert.Contains("tool_failed", source);
        Assert.Contains("result_failed", source);
        Assert.True(source.IndexOf("earlier entries omitted", StringComparison.Ordinal) < source.IndexOf("old-29", StringComparison.Ordinal));
    }

    [Fact]
    public void MixedEditsExposeEndingsAndLongLinesStayBounded()
    {
        var mixed = UnifiedDiff.Build("a", "a\r\nb\r\n", "a\nc\n");
        Assert.Contains("CRLF → LF", mixed.Patch);
        Assert.Contains("+c", mixed.Patch);
        Assert.False(mixed.Truncated);
        foreach (var path in new[] { "a", "中文" })
        {
            var huge = UnifiedDiff.Build(path, "", string.Concat(Enumerable.Repeat("🚀", 100_000)));
            Assert.True(huge.Truncated);
            Assert.True(huge.Patch.Length <= UnifiedDiff.MaxPatchChars);
            Assert.Contains("(diff truncated)", huge.Patch);
            _ = new System.Text.UTF8Encoding(false, true).GetBytes(huge.Patch);
        }
    }
}
