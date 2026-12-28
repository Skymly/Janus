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
        var different = new WorkspaceReviews(files.Data).Review("t",files.Workspace,[],"second");
        Assert.False(different.BaselineKnown);
        Assert.Equal(WorkspaceReviewIssue.FirstTurnMismatch, different.Issue);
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
        var damaged = new WorkspaceReviews(fixture.Data).Review("t",fixture.Workspace,[]);
        Assert.False(damaged.BaselineKnown);
        Assert.Equal(WorkspaceReviewIssue.SnapshotInvalid, damaged.Issue);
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
            id = client.CreateSession("review",fixture.Workspace);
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

            var away = Path.Combine(fixture.Root, "away");
            Directory.Move(fixture.Workspace, away);
            try
            {
                var offline = remote.Client.ReviewWorkspace(id);
                Assert.False(offline.BaselineKnown);
                Assert.Empty(offline.Changes);
                Assert.Equal(WorkspaceReviewIssue.CurrentScanIncomplete, offline.Issue);
            }
            finally { Directory.Move(away, fixture.Workspace); }
        }
        await using var reopened = new JanusHost(fixture.Data, new FailingTurnEngine());
        var recovered = reopened.ReviewWorkspace(id);
        Assert.True(recovered.BaselineKnown, recovered.Issue.ToString());
        Assert.True(recovered.SnapshotRecovered);
        Assert.Contains(recovered.Changes, change => change.Attribution == "unattributed");
    }

    [Fact]
    public async Task BlockedSnapshotPublicationPreservesTheOriginalBaselineAcrossRestart()
    {
        using var files = new KnowledgeFixture();
        var path = Path.Combine(files.Workspace, "input.txt");
        File.WriteAllText(path, "private initial text");
        string id, first;
        await using (var host = new JanusHost(files.Data, new FailingTurnEngine()))
        {
            id = host.CreateSession("review", files.Workspace);
            var folder = Directory.CreateDirectory(Path.Combine(files.Data, "workspace-snapshots"));
            var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id)));
            // Block just the destination of the atomic rename, independently of scheduler timing.
            var blocked = folder.CreateSubdirectory(key + ".json");
            Assert.True(host.TryStartTurn(id, "edit", out _));
            first = host.Snapshot.TrySessionOrNull(id)!.Turns.First().Id;
            File.WriteAllText(path, "different");
            var live = host.ReviewWorkspace(id);
            Assert.True(live.BaselineKnown);
            Assert.Contains("-private initial text", Assert.Single(live.Changes).Patch);
            Assert.True(Directory.Exists(blocked.FullName));
        }
        await using var reopened = new JanusHost(files.Data, new FailingTurnEngine());
        Assert.Equal(first, reopened.Snapshot.TrySessionOrNull(id)!.Turns.First().Id);
        var recovered = reopened.ReviewWorkspace(id);
        Assert.True(recovered.BaselineKnown, recovered.Issue.ToString());
        Assert.True(recovered.SnapshotRecovered && recovered.Partial);
        var delta = Assert.Single(recovered.Changes);
        Assert.Equal(("input.txt", "modified", ""), (delta.Path, delta.Kind, delta.Patch));
        File.WriteAllText(path, "private initial text");
        Assert.Empty(reopened.ReviewWorkspace(id).Changes);
    }

    [Theory]
    [InlineData("review")]
    [InlineData("eviction")]
    [InlineData("shutdown")]
    public async Task TemporarySnapshotStoreFailureNeverRebasesOntoEditedFiles(string checkpoint)
    {
        using var files = new KnowledgeFixture();
        var path = Path.Combine(files.Workspace, "data.txt");
        var folder = Path.Combine(files.Data, "workspace-snapshots");
        File.WriteAllText(path, "before");
        File.WriteAllText(folder, "occupied");
        string id;
        await using (var host = new JanusHost(files.Data, new FailingTurnEngine()))
        {
            id = host.CreateSession("review", files.Workspace);
            Assert.True(host.TryStartTurn(id, "edit", out _));
            File.WriteAllText(path, "after");
            var live = host.ReviewWorkspace(id);
            Assert.True(live.BaselineKnown && live.SnapshotPending);
            Assert.Equal("modified", Assert.Single(live.Changes).Kind);
            Assert.Equal("occupied", File.ReadAllText(folder));
            File.Delete(folder);

            if (checkpoint == "review") Assert.False(host.ReviewWorkspace(id).SnapshotPending);
            if (checkpoint == "eviction")
            {
                // The Host keeps four full baselines. The fifth forces the oldest out.
                for (var i = 0; i < 4; i++)
                {
                    var other = host.CreateSession("another", files.Workspace);
                    Assert.True(host.TryStartTurn(other, "read", out _));
                }
            }
            if (checkpoint != "shutdown")
            {
                var first = host.Snapshot.TrySessionOrNull(id)!.Turns.First().Id;
                var persisted = new WorkspaceReviews(files.Data).Review(id, files.Workspace, [], first);
                Assert.True(persisted.BaselineKnown && persisted.SnapshotRecovered);
                Assert.Equal("modified", Assert.Single(persisted.Changes).Kind);
            }
        }
        await using var reopened = new JanusHost(files.Data, new FailingTurnEngine());
        var recovered = reopened.ReviewWorkspace(id);
        Assert.True(recovered.BaselineKnown && recovered.SnapshotRecovered);
        Assert.Equal("modified", Assert.Single(recovered.Changes).Kind);
        File.WriteAllText(path, "before");
        Assert.Empty(reopened.ReviewWorkspace(id).Changes);
    }

    [Fact]
    public void LockedPreviousGenerationCannotDisplaceTheNewFirstTurn()
    {
        using var files = new KnowledgeFixture();
        var path = Path.Combine(files.Workspace, "value.txt");
        var folder = Path.Combine(files.Data, "workspace-snapshots");
        var reviews = new WorkspaceReviews(files.Data);
        File.WriteAllText(path, "old generation");
        reviews.Start("t", files.Workspace, "first");
        var old = Assert.Single(Directory.GetFiles(folder));
        File.WriteAllText(path, "new generation");
        File.WriteAllText(Path.Combine(files.Workspace, ".env.private"), "private content");
        using (var reader = File.OpenRead(old))
        {
            // On Windows this handle denies deletion and replacement of the primary.
            // On Unix it stays attached to the unlinked previous generation.
            reviews.Start("t", files.Workspace, "replacement");
            File.WriteAllText(path, "old generation");
            var restored = new WorkspaceReviews(files.Data);
            Assert.False(restored.Review("t", files.Workspace, [], "unrelated").BaselineKnown);
            var result = restored.Review("t", files.Workspace, [], "replacement");
            Assert.True(result.BaselineKnown && result.SnapshotRecovered && !result.SnapshotPending);
            Assert.Equal("modified", Assert.Single(result.Changes).Kind);
            File.WriteAllText(path, "new generation");
            Assert.Empty(restored.Review("t", files.Workspace, [], "replacement").Changes);
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
            foreach (var saved in Directory.GetFiles(folder))
            {
                var json = File.ReadAllText(saved);
                Assert.DoesNotContain("generation", json);
                Assert.DoesNotContain(".env.private", json);
                Assert.DoesNotContain("private content", json);
            }
        }
        reviews.Forget("t");
        Assert.Empty(Directory.GetFiles(folder));
        Assert.False(new WorkspaceReviews(files.Data).Review("t", files.Workspace, [], "replacement").BaselineKnown);
    }

    [Fact]
    public void UnfinishedOrForgottenWritesCannotResurrectABaseline()
    {
        using var files = new KnowledgeFixture();
        var folder = Path.Combine(files.Data, "workspace-snapshots");
        var reviews = new WorkspaceReviews(files.Data);
        reviews.Start("t", files.Workspace, "first");
        var store = Assert.Single(Directory.GetFiles(folder));
        var abandoned = store + ".interrupted.tmp";
        File.Move(store, abandoned);
        var missing = new WorkspaceReviews(files.Data).Review("t", files.Workspace, [], "first");
        Assert.False(missing.BaselineKnown);
        Assert.Equal(WorkspaceReviewIssue.SnapshotMissing, missing.Issue);
        Directory.CreateDirectory(store);
        var other = Directory.CreateDirectory(Path.ChangeExtension(store, ".recovery"));
        reviews.Start("t", files.Workspace, "later");
        Assert.True(reviews.Review("t", files.Workspace, [], "later").SnapshotPending);
        Assert.Equal(abandoned, Assert.Single(Directory.GetFiles(folder)));
        reviews.Forget("t");
        Directory.Delete(store);
        other.Delete();
        reviews.FlushPending();
        Assert.Equal(abandoned, Assert.Single(Directory.GetFiles(folder)));
        Assert.False(new WorkspaceReviews(files.Data).Review("t", files.Workspace, [], "later").BaselineKnown);
    }

    [Fact]
    public void FailedCurrentScanDoesNotMeanThePersistedBaselineIsMissing()
    {
        using var files = new KnowledgeFixture();
        var path = Path.Combine(files.Workspace, "value.txt");
        File.WriteAllText(path, "original");
        new WorkspaceReviews(files.Data).Start("t", files.Workspace, "first");
        var moved = Path.Combine(files.Root, "offline");
        Directory.Move(files.Workspace, moved);
        var restored = new WorkspaceReviews(files.Data);
        var review = restored.Review("t", files.Workspace, [], "first");
        Assert.False(review.BaselineKnown);
        Assert.True(review.Partial && review.RequiresApproval);
        Assert.Empty(review.Changes);
        Assert.True(review.SnapshotRecovered);
        Assert.Equal(WorkspaceReviewIssue.CurrentScanIncomplete, review.Issue);
        Directory.CreateDirectory(files.Workspace);
        var replacement = restored.Review("t", files.Workspace, [], "first");
        Assert.False(replacement.BaselineKnown);
        Assert.Empty(replacement.Changes);
        Assert.Equal(WorkspaceReviewIssue.WorkspaceMismatch, replacement.Issue);
        Directory.Delete(files.Workspace);
        Directory.Move(moved, files.Workspace);
        File.WriteAllText(path, "changed");
        var available = restored.Review("t", files.Workspace, [], "first");
        Assert.True(available.BaselineKnown && available.SnapshotRecovered);
        Assert.Equal("modified", Assert.Single(available.Changes).Kind);
    }

    [Fact]
    public void ExclusiveReaderAtRestartCannotMakeAnUnreadableSnapshotPermanentlyMissing()
    {
        using var files = new KnowledgeFixture();
        var path = Path.Combine(files.Workspace, "value.txt");
        File.WriteAllText(path, "original");
        new WorkspaceReviews(files.Data).Start("t", files.Workspace, "first");
        File.WriteAllText(path, "changed");
        var restored = new WorkspaceReviews(files.Data);
        var saved = Assert.Single(Directory.GetFiles(Path.Combine(files.Data, "workspace-snapshots")));
        using (File.Open(saved, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var locked = restored.Review("t", files.Workspace, [], "first");
            Assert.False(locked.BaselineKnown);
            Assert.False(locked.SnapshotRecovered);
            Assert.Equal(WorkspaceReviewIssue.SnapshotUnreadable, locked.Issue);
            Assert.Empty(locked.Changes);
        }
        var available = restored.Review("t", files.Workspace, [], "first");
        Assert.True(available.BaselineKnown && available.SnapshotRecovered);
        Assert.Equal("modified", Assert.Single(available.Changes).Kind);
    }

    [Fact]
    public async Task BackgroundLaunchDrainsHostScanAndPreservesRecoveredBaseline()
    {
        if (!OperatingSystem.IsWindows()) return;
        await using var files = new KnowledgeFixture();
        var item = Path.Combine(files.Workspace, "item");
        File.WriteAllText(item, "old");
        new WorkspaceReviews(files.Data).Start("t", files.Workspace, "first");
        var name = "janus-" + Guid.NewGuid().ToString("N");
        using var release = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        using var tools = new WorkspaceTools(new("t", "turn", files.Workspace, "check", new CodingLiteMode(),
            ApprovalPolicy: ApprovalPolicyKind.Bypass), new ApprovalGate(), _ => Task.CompletedTask, default);
        Task<string>? launch = null;
        var reviews = new WorkspaceReviews(files.Data, fileRead: () =>
        {
            Assert.Null(launch);
            launch = tools.StartBackgroundCommandAsync(
                "pwsh.exe -NoProfile -NonInteractive -Command \"$ErrorActionPreference='Stop'; " +
                $"if (-not [Threading.EventWaitHandle]::OpenExisting('{name}').WaitOne(30000)) {{ exit 2 }}; " +
                "[IO.File]::WriteAllText('next','new'); [IO.File]::Move('next','item',$true)\"");
            Assert.False(launch.IsCompleted);
        });
        var interrupted = reviews.Review("t", files.Workspace, [], "first");
        Assert.True(interrupted.SnapshotRecovered && interrupted.Partial);
        Assert.False(interrupted.BaselineKnown);
        Assert.Equal(WorkspaceReviewIssue.BackgroundCommand, interrupted.Issue);
        Assert.Empty(interrupted.Changes);

        Assert.NotNull(launch);
        using var started = System.Text.Json.JsonDocument.Parse(await launch.WaitAsync(TimeSpan.FromSeconds(15)));
        var jobId = started.RootElement.GetProperty("jobId").GetString()!;
        var busy = reviews.Review("t", files.Workspace, [], "first");
        Assert.Equal(WorkspaceReviewIssue.BackgroundCommand, busy.Issue);
        Assert.True(busy.SnapshotRecovered && busy.Partial);
        Assert.False(busy.BaselineKnown);
        Assert.Empty(busy.Changes);
        release.Set();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            deadline.Token.ThrowIfCancellationRequested();
            using var status = System.Text.Json.JsonDocument.Parse(await tools.ReadBackgroundCommandAsync(jobId, 5000));
            if (status.RootElement.GetProperty("status").GetString() == "running") continue;
            Assert.Equal(0, status.RootElement.GetProperty("exitCode").GetInt32());
            break;
        }
        var stable = new WorkspaceReviews(files.Data).Review("t", files.Workspace, [], "first");
        Assert.True(stable.BaselineKnown && stable.SnapshotRecovered);
        Assert.Equal("new", File.ReadAllText(item));
        Assert.Equal("modified", Assert.Single(stable.Changes).Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReviewNeverBlocksAWritingProcessOrPublishesAChangedFile(bool overwrite)
    {
        using var files = new KnowledgeFixture();
        var file = Path.Combine(files.Workspace, "item");
        File.WriteAllText(file, "old" + Environment.NewLine);
        new WorkspaceReviews(files.Data).Start("t", files.Workspace, "first");
        int reads = 0;
        var reader = new WorkspaceReviews(files.Data, fileRead: () =>
        {
            Assert.Equal(1, ++reads);
            bool windows = OperatingSystem.IsWindows();
            var start = new System.Diagnostics.ProcessStartInfo(windows ? "cmd.exe" : "/bin/sh")
            {
                WorkingDirectory = files.Workspace, CreateNoWindow = true, UseShellExecute = false
            };
            if (windows) start.Arguments = overwrite ? "/d /c echo new>item" : "/d /c exit 0";
            else
            {
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add(overwrite ? "echo new > item" : "exit 0");
            }
            using var child = System.Diagnostics.Process.Start(start)!;
            Assert.True(child.WaitForExit(5000));
            Assert.Equal(0, child.ExitCode);
        });
        var observed = reader.Review("t", files.Workspace, [], "first");
        Assert.Equal(1, reads);
        Assert.Equal(!overwrite, observed.BaselineKnown);
        Assert.Empty(observed.Changes);
        Assert.Equal(overwrite ? WorkspaceReviewIssue.CurrentScanIncomplete : WorkspaceReviewIssue.None, observed.Issue);
        var stable = new WorkspaceReviews(files.Data).Review("t", files.Workspace, [], "first");
        Assert.True(stable.BaselineKnown && stable.SnapshotRecovered);
        if (overwrite) Assert.Equal("modified", Assert.Single(stable.Changes).Kind);
        else Assert.Empty(stable.Changes);
    }

    private sealed class ScanClock : TimeProvider
    {
        private long _now;
        public override long TimestampFrequency => 1000;
        internal long Step { get; set; } = 351;
        public override long GetTimestamp() => _now += Step;
    }

    [Fact]
    public void ScanBudgetAtRestartDoesNotEraseTheRecoveredBaselineOrInventDeletes()
    {
        using var files = new KnowledgeFixture();
        var path = Path.Combine(files.Workspace, "value.txt");
        File.WriteAllText(path, "original");
        new WorkspaceReviews(files.Data).Start("t", files.Workspace, "first");
        File.WriteAllText(path, "changed");
        var clock = new ScanClock();
        var restored = new WorkspaceReviews(files.Data, clock);
        var limited = restored.Review("t", files.Workspace, [], "first");
        Assert.Equal(WorkspaceReviewIssue.CurrentScanLimit, limited.Issue);
        Assert.True(limited.SnapshotRecovered && limited.Partial && limited.RequiresApproval);
        Assert.False(limited.BaselineKnown);
        Assert.Empty(limited.Changes);
        clock.Step = 1;
        var ready = restored.Review("t", files.Workspace, [], "first");
        Assert.Equal(WorkspaceReviewIssue.None, ready.Issue);
        Assert.True(ready.SnapshotRecovered && ready.BaselineKnown);
        Assert.Equal("modified", Assert.Single(ready.Changes).Kind);
    }

    [Fact]
    public void LastWrittenBytesAreIndependentOfNetChangesAndTime()
    {
        using var files=new KnowledgeFixture();
        var reviews=new WorkspaceReviews(files.Data);
        var root=files.Workspace;
        var path=Path.Combine(root,"source");
        File.WriteAllText(path,"before");
        reviews.Start("t",root);
        File.WriteAllText(path,"edited");
        var stamp=File.GetLastWriteTimeUtc(path);
        var digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("edited"u8));
        Dictionary<string,string?> tracked=new() { ["source"]=digest,["removed"]=digest,[".env"]=digest };
        WorkspaceAudit Read()=>reviews.Review("t",root,tracked.Keys,versions:tracked).Audit!;
        Assert.Contains("与末次编辑一致",Read().Summary);
        File.WriteAllText(path,"script");
        File.SetLastWriteTimeUtc(path,stamp);
        File.WriteAllText(Path.Combine(root,"another"),"new");
        var current=Read();
        Assert.Contains(current.Entries,e=>e.Path=="source" && e.State=="编辑后内容已变" && e.Current!=e.Edited);
        Assert.Contains(current.Entries,e=>e.Path=="removed" && e.State=="已删除");
        Assert.Contains(current.Entries,e=>e.Path=="another" && e.State=="仅磁盘发现");
        Assert.DoesNotContain(".env",current.Summary);
        File.WriteAllText(path,"before");
        Assert.Contains("已还原至起点",Read().Summary);
        Assert.Throws<OperationCanceledException>(()=>reviews.Review("t",root,tracked.Keys,versions:tracked,token:new(true)));
    }
}
