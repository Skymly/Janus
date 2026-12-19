using System.Runtime.InteropServices;
using System.Text;

namespace Janus.Runtime.Tests;

public sealed class WorkspaceCommitTests : IDisposable
{
    private const string Original = "old\noriginal\n";
    private const string External = "old\nexternal\n";
    private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("janus-commit-");
    private readonly ApprovalGate _gate = new();
    private readonly List<RuntimeEvent> _events = [];
    private string Target => Path.Combine(_workspace.FullName, "note.txt");

    public void Dispose() => _workspace.Delete(recursive: true);

    private WorkspaceTools Tools(Action<RuntimeEvent> onEvent, CancellationToken token = default,
        ApprovalPolicyKind policy = ApprovalPolicyKind.Default)
    {
        var request = new TurnRequest("t", "u", _workspace.FullName, "edit", new CodingLiteMode(), ApprovalPolicy: policy);
        return new WorkspaceTools(request, _gate, ev =>
        {
            _events.Add(ev);
            onEvent(ev);
            return Task.CompletedTask;
        }, token);
    }

    [Theory]
    [InlineData("EditFile")]
    [InlineData("MultiEditFile")]
    [InlineData("WriteFile")]
    public async Task ApprovalDoesNotOverwriteSameSizeSaveEvenWithRestoredTimestamp(string tool)
    {
        File.WriteAllText(Target, Original);
        var time = File.GetLastWriteTimeUtc(Target);
        var tools = Tools(ev =>
        {
            if (ev is not ApprovalRequestedEvent approval) return;
            File.WriteAllText(Target, External);
            File.SetLastWriteTimeUtc(Target, time);
            Assert.True(_gate.TryResolve(approval.ApprovalId, true));
        });

        var result = await (tool switch
        {
            "EditFile" => tools.EditFileAsync("note.txt", "old", "new"),
            "MultiEditFile" => tools.MultiEditFileAsync("note.txt", [new("old", "middle"), new("middle", "new")]),
            _ => tools.WriteFileAsync("note.txt", "new\noriginal\n")
        });

        Assert.Single(_events.OfType<ApprovalRequestedEvent>());
        Assert.Equal(External, File.ReadAllText(Target));
        AssertConflict(tools, result);
    }

    [Theory]
    [InlineData("replace")]
    [InlineData("replace-identical")]
    [InlineData("recreate-identical")]
    [InlineData("delete")]
    [InlineData("create")]
    public async Task ApprovalIsBoundToTargetIdentityAndExistence(string mutation)
    {
        if (mutation != "create") File.WriteAllText(Target, Original);
        var expected = mutation.EndsWith("-identical") ? Original : External;
        var tools = Tools(ev =>
        {
            if (ev is not ApprovalRequestedEvent approval) return;
            switch (mutation)
            {
                case "create": File.WriteAllText(Target, expected); break;
                case "delete": File.Delete(Target); break;
                case "recreate-identical":
                    File.Delete(Target);
                    File.WriteAllText(Target, expected);
                    break;
                default:
                    File.WriteAllText(Target + ".tmp", expected);
                    File.Move(Target + ".tmp", Target, overwrite: true);
                    break;
            }
            Assert.True(_gate.TryResolve(approval.ApprovalId, true));
        });

        var result = mutation == "create" ? await tools.WriteFileAsync("note.txt", "new")
            : await tools.EditFileAsync("note.txt", "old", "new");
        Assert.Single(_events.OfType<ApprovalRequestedEvent>());
        if (mutation == "delete") Assert.False(File.Exists(Target));
        else Assert.Equal(expected, File.ReadAllText(Target));
        Assert.Equal(mutation == "delete" ? 0 : 1, _workspace.GetFiles().Length);
        AssertConflict(tools, result);
    }

    [Theory]
    [InlineData(ApprovalPolicyKind.Default, false)]
    [InlineData(ApprovalPolicyKind.Auto, false)]
    [InlineData(ApprovalPolicyKind.Bypass, false)]
    [InlineData(ApprovalPolicyKind.Default, true)]
    public async Task NormalEditPreservesEarlierChangesBomAndLineEndings(ApprovalPolicyKind policy, bool grant)
    {
        var text = "old\r\nexternal\r\n";
        File.WriteAllText(Target, text, Encoding.Unicode);
        if (grant) _gate.Grant("t", ApprovalKind.WriteFile);
        var tools = Tools(ev =>
        {
            if (ev is ApprovalRequestedEvent approval) Assert.True(_gate.TryResolve(approval.ApprovalId, true));
        }, policy: policy);
        Assert.StartsWith("Edited", await tools.EditFileAsync("note.txt", "old\n", "new\n"));
        Assert.Equal(grant || policy != ApprovalPolicyKind.Default ? 0 : 1, _events.OfType<ApprovalRequestedEvent>().Count());
        var patch = Assert.Single(_events.OfType<FileChangeEvent>());
        Assert.Equal(FileChangeStatus.Applied, patch.Status);
        Assert.Contains("-old\n+new\n external", patch.Patch);
        Assert.Equal(1, tools.Checks.Version);
        Assert.Equal(1, tools.DeliverableVersion);
        Assert.Equal(Encoding.Unicode.GetBytes("\uFEFFnew\r\nexternal\r\n"), File.ReadAllBytes(Target));
        Assert.Single(_workspace.GetFiles());
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("utf8-bom")]
    [InlineData("utf16-be")]
    [InlineData("utf32")]
    [InlineData("utf32-be")]
    public async Task WholeFileWritePreservesEncodingAndAttributesAndOnlyRecordsRealChanges(string format)
    {
        Encoding encoding = format switch
        {
            "utf8" => new UTF8Encoding(false),
            "utf8-bom" => new UTF8Encoding(true),
            "utf16-be" => Encoding.BigEndianUnicode,
            "utf32" => Encoding.UTF32,
            _ => new UTF32Encoding(true, true)
        };
        const string text = "换行\r\n🌏\n";
        File.WriteAllText(Target, text, encoding);
        if (OperatingSystem.IsWindows()) File.SetAttributes(Target, FileAttributes.Hidden | FileAttributes.Archive);
        else File.SetUnixFileMode(Target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var modified = File.GetLastWriteTimeUtc(Target);
        var tools = Tools(_ => { }, policy: ApprovalPolicyKind.Auto);
        Assert.StartsWith("Wrote", await tools.WriteFileAsync("note.txt", text));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(Target));
        Assert.Empty(_events.OfType<FileChangeEvent>());
        Assert.Equal(0, tools.Checks.Version);
        Assert.Equal(0, tools.DeliverableVersion);

        const string updated = "新🌏\n";
        Assert.StartsWith("Wrote", await tools.WriteFileAsync("note.txt", updated));
        Assert.Equal(encoding.GetPreamble().Concat(encoding.GetBytes(updated)), File.ReadAllBytes(Target));
        if (OperatingSystem.IsWindows()) Assert.True(File.GetAttributes(Target).HasFlag(FileAttributes.Hidden));
        else Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Target));
        Assert.Equal(FileChangeStatus.Applied, Assert.Single(_events.OfType<FileChangeEvent>()).Status);
        Assert.Equal(1, tools.Checks.Version);
        Assert.Equal(1, tools.DeliverableVersion);
        Assert.Single(_workspace.GetFiles());
    }

    [Theory]
    [InlineData(ApprovalPolicyKind.Auto)]
    [InlineData(ApprovalPolicyKind.Bypass)]
    [InlineData(ApprovalPolicyKind.Default)]
    public async Task NonInteractiveApprovalsAlsoRevalidate(ApprovalPolicyKind policy)
    {
        File.WriteAllText(Target, Original);
        if (policy == ApprovalPolicyKind.Default) _gate.Grant("t", ApprovalKind.WriteFile);
        var tools = Tools(ev =>
        {
            if (ev is ApprovalEvaluatedEvent) File.WriteAllText(Target, External);
        }, policy: policy);
        AssertConflict(tools, await tools.WriteFileAsync("note.txt", "new"));
        Assert.Single(_events.OfType<ApprovalEvaluatedEvent>());
        Assert.Empty(_events.OfType<ApprovalRequestedEvent>());
        Assert.Equal(External, File.ReadAllText(Target));
    }

    [Theory]
    [InlineData("decline")]
    [InlineData("cancel")]
    [InlineData("cancel-after-approval")]
    public async Task DeclineAndCancellationDoNotCommit(string decision)
    {
        File.WriteAllText(Target, Original);
        using var stop = new CancellationTokenSource();
        var tools = Tools(ev =>
        {
            if (ev is ApprovalRequestedEvent approval)
            {
                File.WriteAllText(Target, External);
                if (decision == "cancel") stop.Cancel();
                else Assert.True(_gate.TryResolve(approval.ApprovalId, decision != "decline"));
            }
            if (ev is ApprovalResolvedEvent && decision == "cancel-after-approval") stop.Cancel();
        }, stop.Token);
        var write = tools.WriteFileAsync("note.txt", "new");
        if (decision == "decline") Assert.Contains("declined", await write);
        else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write);
        Assert.Equal(External, File.ReadAllText(Target));
        Assert.DoesNotContain(_events.OfType<FileChangeEvent>(), e => e.Status == FileChangeStatus.Applied);
        Assert.Equal(0, tools.Checks.Version);
        Assert.Equal(0, tools.DeliverableVersion);
    }

    [Fact]
    public async Task NewFileApprovalIsBoundToTheParentDirectory()
    {
        var folder = _workspace.CreateSubdirectory("folder").FullName;
        var tools = Tools(ev =>
        {
            if (ev is not ApprovalRequestedEvent approval) return;
            Directory.Move(folder, folder + "-away");
            Directory.CreateDirectory(folder);
            Assert.True(_gate.TryResolve(approval.ApprovalId, true));
        });
        AssertConflict(tools, await tools.WriteFileAsync("folder/new.txt", "new"));
        Assert.Empty(_workspace.GetFiles("*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MultiLinkedTargetsDoNotModifyUnapprovedNames(bool duringApproval)
    {
        File.WriteAllText(Target, Original);
        var other = Path.Combine(_workspace.FullName, ".env");
        void Link() => Assert.True(OperatingSystem.IsWindows()
            ? CreateHardLinkW(other, Target, IntPtr.Zero)
            : link(Target, other) == 0);
        if (!duringApproval) Link();
        var tools = Tools(ev =>
        {
            if (ev is not ApprovalRequestedEvent approval) return;
            if (duringApproval) Link();
            Assert.True(_gate.TryResolve(approval.ApprovalId, true));
        });
        tools.Checks.Record(new CheckResult("test", "suite", 0, ["example"], [], true));
        AssertConflict(tools, await tools.EditFileAsync("note.txt", "old", "new"));
        Assert.True(tools.Checks.Open);
        Assert.Single(_events.OfType<ToolCallEvent>(), e => e.Name == "WriteConflict");
        Assert.Equal(Original, File.ReadAllText(Target));
        Assert.Equal(Original, File.ReadAllText(other));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string name, string existing, IntPtr security);

    [DllImport("libc")]
    private static extern int link(string existing, string name);

    [Theory]
    [InlineData(".env", "public.txt")]
    [InlineData("public.txt", ".env")]
    public async Task BothNamesAreCheckedForSensitiveWrites(string targetName, string aliasName)
    {
        var target = Path.Combine(_workspace.FullName, targetName);
        File.WriteAllText(target, Original);
        File.CreateSymbolicLink(Path.Combine(_workspace.FullName, aliasName), target);
        _gate.Grant("t", ApprovalKind.WriteFile);
        var tools = Tools(ev =>
        {
            if (ev is ApprovalRequestedEvent approval)
                Assert.True(_gate.TryResolve(approval.ApprovalId, false));
        }, policy: ApprovalPolicyKind.Auto);
        await tools.WriteFileAsync(aliasName, "new");
        var prompt = Assert.Single(_events.OfType<ApprovalRequestedEvent>());
        Assert.True(prompt.SingleUse);
        Assert.Contains(aliasName, prompt.Summary);
        Assert.Contains(targetName, prompt.Summary);
        Assert.Equal(Original, File.ReadAllText(target));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFileApprovalAlwaysNamesAnOrdinaryWorkspaceFile(bool exists)
    {
        var sensitive = Path.Combine(_workspace.FullName, ".env");
        if (exists) File.WriteAllText(sensitive, Original);
        _gate.Grant("t", ApprovalKind.WriteFile);
        var tools = Tools(ev =>
        {
            if (ev is ApprovalRequestedEvent approval) Assert.True(_gate.TryResolve(approval.ApprovalId, false));
        }, policy: ApprovalPolicyKind.Auto);
        const string name = ".env::$DATA";
        if (OperatingSystem.IsWindows())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => tools.WriteFileAsync(name, "new"));
            Assert.Empty(_events);
            Assert.Equal(0, tools.Checks.Version);
        }
        else
        {
            // A colon in a Unix file name carries no stream semantics.
            Assert.StartsWith("Wrote", await tools.WriteFileAsync(name, "new"));
            Assert.Equal("new", File.ReadAllText(Path.Combine(_workspace.FullName, name)));
        }
        if (exists) Assert.Equal(Original, File.ReadAllText(sensitive));
        else Assert.False(File.Exists(sensitive));
    }

    [Fact]
    public async Task HistoryUsesOneCanonicalNameAndTheFirstCommittedBaseline()
    {
        File.WriteAllText(Target, Original);
        File.CreateSymbolicLink(Path.Combine(_workspace.FullName, "alias.txt"), Target);
        var tools = Tools(_ => { }, policy: ApprovalPolicyKind.Auto);
        Assert.StartsWith("Edited", await tools.EditFileAsync("alias.txt", "old", "middle"));
        Assert.StartsWith("Edited", await tools.EditFileAsync("note.txt", "middle", "new"));
        var changes = _events.OfType<FileChangeEvent>().ToArray();
        Assert.Equal(2, changes.Length);
        Assert.All(changes, e => Assert.Equal("note.txt", e.Path));
        Assert.Contains("-old\n+new", changes[1].Patch);
        Assert.DoesNotContain("middle", changes[1].Patch);
    }

    [Fact]
    public async Task ExternalChangeInvalidatesPassingChecksWithoutAdvancingTheEditVersion()
    {
        File.WriteAllText(Target, Original);
        var tools = Tools(ev =>
        {
            if (ev is ApprovalEvaluatedEvent) File.WriteAllText(Target, External);
        }, policy: ApprovalPolicyKind.Auto);
        var pass = new CheckResult("test", "suite", 0, ["example"], [], true);
        tools.Checks.Record(pass);
        Assert.False(tools.Checks.Open);
        AssertConflict(tools, await tools.WriteFileAsync("note.txt", "new"));
        Assert.True(tools.Checks.Open);
        Assert.Contains("待复测", tools.Checks.Summary);
        tools.Checks.Record(pass);
        Assert.False(tools.Checks.Open);
    }

    [Fact]
    public async Task EmptyFileAndLineEndingOnlyChangesProduceDistinctPatches()
    {
        var tools = Tools(_ => { }, policy: ApprovalPolicyKind.Auto);
        await tools.WriteFileAsync("empty.txt", "");
        File.WriteAllText(Target, "one\r\ntwo\r\n");
        await tools.WriteFileAsync("note.txt", "one\ntwo\n");
        var changes = _events.OfType<FileChangeEvent>().ToArray();
        Assert.Equal(2, changes.Length);
        Assert.Contains("--- /dev/null\n+++ b/empty.txt", changes[0].Patch);
        Assert.Contains("CRLF", changes[1].Patch);
        Assert.Contains("LF", changes[1].Patch);
        Assert.Equal("one\ntwo\n", File.ReadAllText(Target));
        Assert.Equal(2, tools.Checks.Version);
    }

    [Fact]
    public async Task MixedLineEndingsCannotBeReportedAsAnIdenticalSummary()
    {
        File.WriteAllText(Target, "a\r\nb\n");
        var tools = Tools(_ => { }, policy: ApprovalPolicyKind.Auto);
        Assert.StartsWith("Wrote", await tools.WriteFileAsync("note.txt", "a\nb\r\n"));
        var applied = Assert.Single(_events.OfType<FileChangeEvent>());
        Assert.Contains("1: CRLF → LF", applied.Patch);
        Assert.Contains("2: LF → CRLF", applied.Patch);
        Assert.Equal("a\nb\r\n", File.ReadAllText(Target));
    }

    [Fact]
    public async Task RetargetedLinkCannotRedirectAnApprovalOrModifyTheOldTarget()
    {
        File.WriteAllText(Target, Original);
        var other = Path.Combine(_workspace.FullName, "other.txt");
        File.WriteAllText(other, Original);
        var alias = Path.Combine(_workspace.FullName, "alias.txt");
        File.CreateSymbolicLink(alias, Target);
        var tools = Tools(ev =>
        {
            if (ev is not ApprovalRequestedEvent approval) return;
            File.Delete(alias);
            File.CreateSymbolicLink(alias, other);
            Assert.True(_gate.TryResolve(approval.ApprovalId, true));
        });
        AssertConflict(tools, await tools.EditFileAsync("alias.txt", "old", "new"));
        Assert.Equal(Original, File.ReadAllText(Target));
        Assert.Equal(Original, File.ReadAllText(other));
    }

    [Fact]
    public async Task OnlyAnInterruptedWriteMayBeRolledBackUnderAnAdvisoryLock()
    {
        foreach (var (output, cut, other) in new[]
        {
            ("new", 2, false),
            ("new value longer than the original", 17, false),
            ("new\noriginal\n", 7, false),
            ("new value longer than the original", 5, true)
        })
        {
            File.WriteAllText(Target, Original);
            await using (var target = new InterruptedFile(Target, cut, other))
            {
                var failure = await Assert.ThrowsAsync<IOException>(() => WorkspaceFileVersion.OverwriteAsync(
                    target, Encoding.UTF8.GetBytes(Original), Encoding.UTF8.GetBytes(output), mandatoryLock: false));
                Assert.Contains("interrupted", failure.Message);
                Assert.True(target.Injected);
            }
            Assert.Equal(other ? External : Original, File.ReadAllText(Target));
        }
    }

    private sealed class InterruptedFile(string path, int cut, bool other)
        : FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1, true)
    {
        internal bool Injected { get; private set; }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            if (Injected)
            {
                await base.WriteAsync(buffer, token);
                return;
            }
            Injected = true;
            await base.WriteAsync(buffer[..cut], token);
            if (other)
            {
                Position = 0;
                await base.WriteAsync(Encoding.UTF8.GetBytes(External), token);
            }
            throw new IOException("interrupted after a partial write");
        }
    }

    [Fact]
    public async Task BusyFileAtCommitIsNotTruncatedAndRetryUsesFreshBaseline()
    {
        File.WriteAllText(Target, Original);
        FileStream? writer = null;
        var tools = Tools(ev =>
        {
            if (ev is not ApprovalRequestedEvent approval) return;
            if (writer == null) writer = File.Open(Target, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.True(_gate.TryResolve(approval.ApprovalId, true));
        });
        try { AssertConflict(tools, await tools.EditFileAsync("note.txt", "old", "new")); }
        finally { writer?.Dispose(); }
        Assert.Equal(Original, File.ReadAllText(Target));
        File.WriteAllText(Target, External);
        Assert.StartsWith("Edited", await tools.EditFileAsync("note.txt", "old", "new"));
        Assert.Equal(2, _events.OfType<ApprovalRequestedEvent>().Count());
        var applied = Assert.Single(_events.OfType<FileChangeEvent>());
        Assert.Contains(" external", applied.Patch);
        Assert.DoesNotContain("original", applied.Patch);
        Assert.Equal(1, tools.Checks.Version);
    }

    private void AssertConflict(WorkspaceTools tools, string result)
    {
        Assert.Contains("conflict", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_events.OfType<FileChangeEvent>(), e => e.Status == FileChangeStatus.Applied);
        Assert.Equal(0, tools.DeliverableVersion);
        Assert.Equal(0, tools.Checks.Version);
    }
}
