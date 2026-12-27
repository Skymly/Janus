using System.Net;
using System.Net.Sockets;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class WorkspaceReviewTests
{
    [Fact]
    public void BaselineFollowsFirstTurnAndTruncatedEndingsArePartial()
    {
        using var files = new KnowledgeFixture();
        var path = Path.Combine(files.Workspace, "lines.txt");
        var reviews = new WorkspaceReviews(files.Data);
        File.WriteAllText(path, string.Concat(Enumerable.Repeat("a\r\n", 8000)));
        reviews.Start("t",files.Workspace,"first");
        File.WriteAllText(path, string.Concat(Enumerable.Repeat("a\n", 8000)));
        var live = reviews.Review("t",files.Workspace,[],"first");
        Assert.True(live.Partial);
        Assert.Contains("diff truncated", Assert.Single(live.Changes).Patch);
        Assert.False(new WorkspaceReviews(files.Data).Review("t",files.Workspace,[],"second").BaselineKnown);
        reviews.Start("t","relative-path","second");
        Assert.False(new WorkspaceReviews(files.Data).Review("t",files.Workspace,[],"first").BaselineKnown);
    }

    [Fact]
    public void PreviouslyOmittedEntriesStayUnknownAfterRestart()
    {
        using var fixture = new KnowledgeFixture();
        var file = Path.Combine(fixture.Workspace, "oversize.txt");
        File.WriteAllText(file,new string('a',140_000));
        File.WriteAllText(Path.Combine(fixture.Workspace,".env.test"),"omitted-body");
        var reviews = new WorkspaceReviews(fixture.Data);
        reviews.Start("t",fixture.Workspace);
        var store = Assert.Single(Directory.GetFiles(Path.Combine(fixture.Data,"workspace-snapshots")));
        var stored = File.ReadAllText(store);
        Assert.DoesNotContain("omitted-body",stored);
        Assert.DoesNotContain("oversize",stored);
        Assert.DoesNotContain(".env",stored);
        File.WriteAllText(file,"small now");
        foreach (var reader in new[]{reviews,new WorkspaceReviews(fixture.Data)})
        {
            var review = reader.Review("t",fixture.Workspace,[]);
            Assert.True(review.BaselineKnown && review.Partial && review.RequiresApproval);
            Assert.Empty(review.Changes);
        }
        File.WriteAllText(store,"{}");
        Assert.False(new WorkspaceReviews(fixture.Data).Review("t",fixture.Workspace,[]).BaselineKnown);
    }

    [Fact]
    public void PersistedBaselineUsesDigestsAndRecordedPathsDoNotProveAuthorship()
    {
        using var fixture = new KnowledgeFixture();
        var file = Path.Combine(fixture.Workspace, "input.txt");
        File.WriteAllText(file,"private-original-body");
        var reviews = new WorkspaceReviews(fixture.Data);
        reviews.Start("t",fixture.Workspace);
        var store = Assert.Single(Directory.GetFiles(Path.Combine(fixture.Data,"workspace-snapshots")));
        Assert.DoesNotContain("private-original-body", File.ReadAllText(store));
        File.WriteAllText(file,"other-person");
        var live = reviews.Review("t",fixture.Workspace,["input.txt"]);
        Assert.Contains("other-person",Assert.Single(live.Changes).Patch);
        Assert.True(live.RequiresApproval);
        Assert.Equal("unattributed",live.Changes[0].Attribution);
        var reopened = new WorkspaceReviews(fixture.Data);
        var recovered = reopened.Review("t",fixture.Workspace,["input.txt"]);
        Assert.True(recovered.SnapshotRecovered && recovered.BaselineKnown && recovered.Partial);
        Assert.Empty(Assert.Single(recovered.Changes).Patch);
        File.WriteAllText(file,"private-original-body");
        Assert.Empty(reopened.Review("t",fixture.Workspace,["input.txt"]).Changes);
    }

    [Fact]
    public async Task NetReviewComparesActualFilesAcrossTurnsAndMarksUnattributedChanges()
    {
        using var fixture = new KnowledgeFixture();
        string PathOf(string path) => Path.Combine(fixture.Workspace, path);
        File.WriteAllText(PathOf("mine.txt"), "my original change");
        File.WriteAllText(PathOf("edit.txt"), "one\ntwo");
        File.WriteAllText(PathOf("rename.txt"), "preserve");
        File.WriteAllText(PathOf("restore.txt"), "old");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        string id;
        await using (var owner = await LocalAhp.ListenAsync(fixture.Data, new FailingTurnEngine(), port))
        {
            var client = owner.Client;
            id = client.CreateThread("review",fixture.Workspace);
            Assert.True(client.TryStartTurn(id, "first", out _));
            File.WriteAllText(PathOf("edit.txt"),"one\nintermediate");
            File.WriteAllText(PathOf("restore.txt"),"new");
            File.WriteAllText(PathOf("discard.txt"),"temporary");
            Assert.Equal(3,client.ReviewWorkspace(id).Changes.Length);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (client.FindActiveTurn(id) is not null) await Task.Delay(10,timeout.Token);
            Assert.True(client.TryStartTurn(id, "second", out _));
            File.WriteAllText(PathOf("edit.txt"),"one\nfinal\nthree");
            File.WriteAllText(PathOf("restore.txt"),"old");
            File.Delete(PathOf("discard.txt"));
            File.Move(PathOf("rename.txt"),PathOf("renamed.txt"));
            File.WriteAllText(PathOf("generated.txt"),"from command");
            await using var remote = await LocalAhp.ListenOrAttachAsync(fixture.Data,new ScriptedTurnEngine(),port);
            var count = remote.Client.ReviewWorkspace(id, existingOnly: true);
            Assert.NotNull(count.ExistingRecorded);
            Assert.Empty(count.Changes);
            Assert.False(count.BaselineKnown);
            var review = remote.Client.ReviewWorkspace(id);
            Assert.True(review.BaselineKnown);
            Assert.False(review.Partial);
            Assert.Equal(4,review.Changes.Length);
            Assert.Equal(4,review.Changes.Sum(c => c.Added));
            Assert.Equal(2,review.Changes.Sum(c => c.Removed));
            Assert.DoesNotContain(review.Changes,c => c.Path is "restore.txt" or "discard.txt" or "mine.txt");
            Assert.Contains("+final",Assert.Single(review.Changes,c=>c.Path=="edit.txt").Patch);
            Assert.Contains(review.Changes,c => c.Path=="generated.txt" && c.Kind=="added");
            Assert.Contains(review.Changes,c => c.Path=="rename.txt" && c.Kind=="deleted");
            Assert.Contains(review.Changes,c => c.Path=="renamed.txt" && c.Kind=="added");
            File.WriteAllText(PathOf("large.txt"), new string('l',200_000));
            Assert.True(client.ReviewWorkspace(id).Partial);
            Assert.Equal("my original change", File.ReadAllText(PathOf("mine.txt")));
        }
        await using var reopened = new JanusHost(fixture.Data, new FailingTurnEngine());
        var recovered = reopened.ReviewWorkspace(id);
        Assert.True(recovered.BaselineKnown);
        Assert.True(recovered.SnapshotRecovered);
        Assert.Contains(recovered.Changes, change => change.Attribution == "unattributed");
    }
}
