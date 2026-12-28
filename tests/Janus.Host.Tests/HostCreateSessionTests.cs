using System.Text.Json.Nodes;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostCreateSessionTests
{
    [Fact]
    public async Task CreateSessionRejectsMissingCodingWorkspace()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-create-ws-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var missing = Path.Combine(data, "missing-workspace");

        var before = host.Snapshot.Sessions.Select(t => t.Id).ToArray();
        var log = Path.Combine(data,"rollout.jsonl");
        var bytes = File.Exists(log) ? File.ReadAllBytes(log) : [];
        void AssertUnchanged()
        {
            Assert.Equal(before,host.Snapshot.Sessions.Select(t => t.Id));
            Assert.Equal(bytes, File.Exists(log) ? File.ReadAllBytes(log) : Array.Empty<byte>());
        }
        var missingResult = Create(host, missing, "coding");
        Assert.False(missingResult.Ok);
        Assert.Equal(WorkspacePath.MissingFolder, missingResult.Error);
        Assert.True(string.IsNullOrEmpty(missingResult.ThreadId));
        AssertUnchanged();

        var emptyResult = Create(host, "", "coding");
        Assert.False(emptyResult.Ok);
        Assert.Equal(WorkspacePath.MissingFolder, emptyResult.Error);
        AssertUnchanged();

        var folder = Path.Combine(data, "ws");
        Directory.CreateDirectory(folder);
        var accepted = Create(host, folder, "coding");
        Assert.True(accepted.Ok);
        Assert.False(string.IsNullOrWhiteSpace(accepted.ThreadId));
        Assert.Equal(folder, host.FindSession(accepted.ThreadId!)!.Workspace);

        var cowork = Create(host, "", "cowork");
        Assert.True(cowork.Ok);
        Assert.False(string.IsNullOrWhiteSpace(cowork.ThreadId));
        Assert.Equal(Path.Combine(data, "cowork"), host.FindSession(cowork.ThreadId!)!.Workspace);
    }

    private static ThreadIdResult Create(JanusHost host, string workspace, string mode)
    {
        var args = new JsonObject
        {
            ["title"] = "Demo",
            ["workspace"] = workspace,
            ["mode"] = mode
        };
        return Assert.IsType<ThreadIdResult>(AhpMethods.Dispatch(host, AhpMethods.SessionCreate, args));
    }
}
