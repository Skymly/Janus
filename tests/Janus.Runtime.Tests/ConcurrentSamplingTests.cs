using System.Text.Json;

namespace Janus.Runtime.Tests;

public sealed class ConcurrentSamplingTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("janus-sample-");
    private readonly List<RuntimeEvent> _events = [];
    private static bool Windows => OperatingSystem.IsWindows();
    public void Dispose() => _root.Delete(true);
    private string PathOf(string name) => Path.Combine(_root.FullName, name);

    private WorkspaceTools Tools() => new(new("t", "turn", _root.FullName, "check", new CodingLiteMode(),
        ApprovalPolicy: ApprovalPolicyKind.Bypass), new ApprovalGate(),
        e => { _events.Add(e); return Task.CompletedTask; }, default);

    // Keep exercising actual writes *while the handle is open*, including
    // Windows share compatibility and detached-file detection. A Janus-managed
    // job must now wait for the scan to drain (see BackgroundSamplingTests).
    private async Task ExternalWrite(string command)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Windows ? "cmd.exe" : "/bin/sh")
        {
            WorkingDirectory = _root.FullName, CreateNoWindow = true, UseShellExecute = false
        };
        if (Windows) start.Arguments = "/d /c " + command;
        else
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(command);
        }
        using var process = System.Diagnostics.Process.Start(start)!;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await process.WaitForExitAsync(deadline.Token); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public async Task RecheckCannotBlockBackgroundRedirectionOrCertifyTheOldBytes()
    {
        Directory.CreateDirectory(PathOf("src"));
        var file = PathOf("src/item");
        File.WriteAllText(file, "old" + Environment.NewLine);
        using var tools = Tools();
        await tools.RunCommandToolAsync(Windows ? @"type src\item" : "cat src/item",
            expectedStdout: "old", checkPaths: ["src"]);
        Assert.Equal(1, tools.Checks.CurrentPasses);

        int reads = 0;
        await tools.RecheckAsync(whileReading: async () =>
        {
            Assert.Equal(1, ++reads);
            await ExternalWrite(Windows ? @"echo new>src\item" : "echo new > src/item");
        });

        Assert.Equal(1, reads);
        Assert.Equal("new" + Environment.NewLine, File.ReadAllText(file));
        Assert.Equal(0, tools.Checks.CurrentPasses);
        Assert.True(tools.Checks.NeedsReview);
        var drift = Assert.Single(_events.OfType<ToolCallEvent>(), e => e.Name == "InputDrift");
        Assert.Equal(InputProblem.Changed, JsonSerializer.Deserialize<InputDrift>(drift.Arguments)!.Problem);
    }

    [Theory]
    [InlineData("replace")]
    [InlineData("delete")]
    [InlineData("rename")]
    [InlineData("add")]
    [InlineData("directory")]
    [InlineData("control")]
    public async Task BackgroundChangesDuringDirectorySampleDoNotPublishATornInput(string operation)
    {
        Directory.CreateDirectory(PathOf("src"));
        File.WriteAllText(PathOf("src/item"), "abc");
        File.WriteAllText(PathOf("next"), "xyz");
        var command = operation switch
        {
            "replace" => Windows ? @"move /y next src\item >nul" : "mv -f next src/item",
            "delete" => Windows ? @"del src\item" : "rm src/item",
            "rename" => Windows ? @"ren src\item other" : "mv src/item src/other",
            "directory" => Windows ? "ren src changed" : "mv src changed",
            "add" => Windows ? @"echo plus>src\extra" : "echo plus > src/extra",
            _ => "echo done>elsewhere"
        };
        var original = await new VerificationInputs(_root.FullName, default).CaptureAsync(["src"]);
        Assert.NotNull(original);
        var result = await new VerificationInputs(_root.FullName, default,
            () => new ValueTask(ExternalWrite(command))).SampleAsync(["src"]);

        switch (operation)
        {
            case "replace": Assert.Equal("xyz", File.ReadAllText(PathOf("src/item"))); break;
            case "delete": Assert.False(File.Exists(PathOf("src/item"))); break;
            case "rename": Assert.Equal("abc", File.ReadAllText(PathOf("src/other"))); break;
            case "directory": Assert.Equal("abc", File.ReadAllText(PathOf("changed/item"))); break;
            case "add": Assert.True(File.Exists(PathOf("src/extra"))); break;
            default:
                Assert.True(File.Exists(PathOf("elsewhere")));
                Assert.Equal(original, result.Stamp);
                return;
        }
        Assert.Null(result.Stamp);
        Assert.Null(result.Parts);
        Assert.Equal(InputProblem.Changed, result.Problem);
        var fresh = await new VerificationInputs(_root.FullName, default).CaptureAsync(["src"]);
        Assert.NotNull(fresh);
        Assert.NotEqual(original, fresh);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task SameSizeOverwriteCannotReuseAReadPrefix(bool keepWriterOpen, bool restoreTime)
    {
        var file = PathOf("input");
        File.WriteAllText(file, new string('A', 100_000));
        var when = File.GetLastWriteTimeUtc(file);
        FileStream? writer = null;
        int blocks = 0;
        try
        {
            var sample = await new VerificationInputs(_root.FullName, default, () =>
            {
                if (++blocks == 1)
                {
                    writer = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    writer.Write("B"u8);
                    writer.Flush(true);
                    if (!keepWriterOpen) writer.Dispose();
                    if (restoreTime) File.SetLastWriteTimeUtc(file, when);
                }
                return ValueTask.CompletedTask;
            }).SampleAsync(["input"]);
            Assert.True(blocks > 0);
            writer?.Dispose();
            Assert.Equal('B', File.ReadAllText(file)[0]);
            Assert.Null(sample.Stamp);
            Assert.Null(sample.Parts);
            Assert.Equal(InputProblem.Changed, sample.Problem);
        }
        finally { writer?.Dispose(); }
    }

    [Fact]
    public async Task ExistingWriterCanChangeAnAlreadyReadFileWhileTheNextFileIsOpen()
    {
        var first = PathOf("a");
        File.WriteAllText(first, "abc");
        File.WriteAllText(PathOf("b"), "def");
        int reads = 0;
        using var writer = File.OpenHandle(first, FileMode.Open, FileAccess.Write, FileShare.Read);
        var pass = new VerificationInputs(_root.FullName, default)
        {
            WhileReading = () =>
            {
                if (++reads == 2) RandomAccess.Write(writer, "xyz"u8, 0);
                return ValueTask.CompletedTask;
            }
        };
        var result = await pass.SampleAsync(["a", "b"]);
        Assert.Equal(2, reads);
        Assert.Null(result.Stamp);
        Assert.Equal(InputProblem.Changed, result.Problem);
    }

    [Fact]
    public async Task EarlierMissingInputCannotAppearInAnOtherwiseSuccessfulSample()
    {
        File.WriteAllText(PathOf("b"), "value");
        var pass = new VerificationInputs(_root.FullName, default, () =>
        {
            File.WriteAllText(PathOf("a"), "arrived");
            return ValueTask.CompletedTask;
        });
        var result = await pass.SampleAsync(["a", "b"]);
        Assert.Null(result.Stamp);
        Assert.Equal(InputProblem.Changed, result.Problem);
    }

    [Theory]
    [InlineData("append")]
    [InlineData("delete")]
    [InlineData("rename")]
    [InlineData("control")]
    public async Task OpenSamplerAllowsSharedBackgroundEditsAndRejectsDetachedFiles(string action)
    {
        var path = PathOf("input");
        File.WriteAllText(path, "initial");
        var command = action switch
        {
            "append" => "echo another>>input",
            "delete" => Windows ? "del input" : "rm input",
            "rename" => Windows ? "ren input original && copy /y original input >nul" : "mv input original && cp original input",
            _ => "echo done>other"
        };
        var pass = new VerificationInputs(_root.FullName, default)
        {
            WhileReading = () => new ValueTask(ExternalWrite(command))
        };
        var result = await pass.SampleAsync(["input"]);
        switch (action)
        {
            case "append": Assert.Contains("another", File.ReadAllText(path)); break;
            case "delete": Assert.False(File.Exists(path)); break;
            case "rename":
                Assert.Equal("initial", File.ReadAllText(PathOf("original")));
                Assert.Equal("initial", File.ReadAllText(path));
                break;
            default:
                Assert.Equal("done", File.ReadAllText(PathOf("other")).Trim());
                Assert.NotNull(result.Stamp);
                return;
        }
        Assert.Null(result.Stamp);
        Assert.Equal(InputProblem.Changed, result.Problem);
    }
}
