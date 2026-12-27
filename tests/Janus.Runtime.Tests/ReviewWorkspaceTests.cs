namespace Janus.Runtime.Tests;

public sealed class ReviewWorkspaceTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("janus-tools-");
    private WorkspaceTools Tools => new(new TurnRequest("t", "u", _root.FullName, "test", new CodingLiteMode(),
        ApprovalPolicy: ApprovalPolicyKind.Bypass), new ApprovalGate(), _ => Task.CompletedTask, CancellationToken.None);
    public void Dispose() => _root.Delete(true);

    [Fact]
    public async Task UniqueEditsRejectOverlappingStarts()
    {
        var file = Path.Combine(_root.FullName, "demo.txt");
        File.WriteAllText(file, "aaa");
        Assert.Contains("2 occurrences", await Tools.EditFileAsync("demo.txt", "aa", "b"));
        Assert.Equal("aaa", File.ReadAllText(file));
        await Tools.EditFileAsync("demo.txt", "aa", "b", replaceAll: true);
        Assert.Equal("ba", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("abc\n", 1)]
    [InlineData("abc\r\n", 1)]
    [InlineData("abc\n\n", 2)]
    [InlineData("\n", 1)]
    [InlineData("", 0)]
    public void CountsRealLines(string text, int count)
    {
        Assert.Equal(count, UnifiedDiff.Build("a", null, text).Added);
        Assert.Equal(count, UnifiedDiff.Build("a", text, "").Removed);
        Assert.Contains("No newline", UnifiedDiff.Build("a", "abc", "abc\n").Patch);
    }

    [Fact]
    public async Task GrepDistinguishesSkippedAndNoMatch()
    {
        var file = Path.Combine(_root.FullName, "demo.txt");
        File.WriteAllText(file, "mark\n" + new string('a', 1048576 - 5));
        Assert.Contains("1:mark", await Tools.GrepAsync("mark", "demo.txt"));
        Assert.Contains("no matches", await Tools.GrepAsync("absent", "demo.txt"));
        File.AppendAllText(file, "a");
        Assert.Contains("incomplete search", await Tools.GrepAsync("mark", "demo.txt"));
        Assert.Contains("1 files over", await Tools.GrepAsync("mark"));
    }

    [Fact]
    public async Task RepeatedCreateDoesNotRollBackTaskProgressOrDependencies()
    {
        var tools = Tools;
        await tools.TaskCreateAsync("alpha", "a");
        await tools.TaskCreateAsync("beta", "b", ["a"]);
        await tools.TaskUpdateAsync("a", "completed", note: "verified");
        var result = await tools.TaskCreateAsync("alpha", "a");
        Assert.Contains("\"unchanged\":true", result);
        Assert.Contains("\"readyTaskIds\":[\"b\"]", result);
        Assert.Equal("verified", tools.TaskBoardSnapshot[0].Note);
        Assert.Contains("TaskUpdate", await tools.TaskCreateAsync("other", "a"));
        Assert.Equal("alpha", tools.TaskBoardSnapshot[0].Label);
    }
}
