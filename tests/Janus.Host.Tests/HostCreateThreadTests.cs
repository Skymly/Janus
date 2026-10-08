using System.Text.Json.Nodes;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostCreateThreadTests
{
    [Fact]
    public async Task CreateThreadRejectsMissingCodingWorkspace()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-create-ws-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var missing = Path.Combine(data, "missing-workspace");

        var missingResult = Create(host, missing, "coding");
        Assert.False(missingResult.Ok);
        Assert.Equal(WorkspacePath.MissingFolder, missingResult.Error);
        Assert.True(string.IsNullOrEmpty(missingResult.ThreadId));
        Assert.Null(host.FindThread("missing"));

        var emptyResult = Create(host, "", "coding");
        Assert.False(emptyResult.Ok);
        Assert.Equal(WorkspacePath.MissingFolder, emptyResult.Error);
        Assert.Null(host.FindThread(emptyResult.ThreadId ?? ""));

        var folder = Path.Combine(data, "ws");
        Directory.CreateDirectory(folder);
        var accepted = Create(host, folder, "coding");
        Assert.True(accepted.Ok);
        Assert.False(string.IsNullOrWhiteSpace(accepted.ThreadId));
        Assert.Equal(folder, host.FindThread(accepted.ThreadId!)!.Workspace);

        var cowork = Create(host, "", "cowork");
        Assert.True(cowork.Ok);
        Assert.False(string.IsNullOrWhiteSpace(cowork.ThreadId));
        Assert.NotNull(host.FindThread(cowork.ThreadId!));
    }

    private static ThreadIdResult Create(JanusHost host, string workspace, string mode)
    {
        var args = new JsonObject
        {
            ["title"] = "Demo",
            ["workspace"] = workspace,
            ["mode"] = mode
        };
        return Assert.IsType<ThreadIdResult>(AhpMethods.Dispatch(host, AhpMethods.ThreadCreate, args));
    }
}
