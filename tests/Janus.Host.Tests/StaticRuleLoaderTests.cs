using System.Diagnostics;
using System.Text;
using Janus.Host;
using Janus.Runtime;
using Xunit.Abstractions;

namespace Janus.Host.Tests;

public class StaticRuleLoaderTests(ITestOutputHelper output)
{
    [Fact]
    public void ReadsOnlyTopLevelMarkdownInDiscoveryOrder()
    {
        using var fixture = new RuleFixture();
        Assert.Same(StaticRulesSnapshot.Empty, StaticRuleLoader.Load(fixture.Data, fixture.Workspace));
        Assert.Same(StaticRulesSnapshot.Empty, StaticRuleLoader.Load(Path.Combine(fixture.Root, "missing"), ""));

        fixture.WriteData("customizations/rules/z.md", "global-z");
        fixture.WriteData("customizations/rules/A.md", "global-A");
        fixture.WriteData("customizations/rules/nested/hidden.md", "nested-global");
        fixture.WriteData("customizations/rules/ignored.MD", "uppercase-extension");
        fixture.WriteData("rules/legacy.md", "legacy");
        fixture.WriteWorkspace("AGENTS.md", "root");
        fixture.WriteWorkspace(".janus/rules/z.md", "workspace-z");
        fixture.WriteWorkspace(".janus/rules/a.md", "workspace-a");
        fixture.WriteWorkspace(".janus/rules/nested/hidden.md", "nested-workspace");
        fixture.WriteWorkspace(".janus/rules/ignored.txt", "not-markdown");
        fixture.WriteWorkspace(".janus/rules/empty.md", "");
        fixture.WriteWorkspace(".janus/rules/bom.md", "\uFEFF");

        var rules = StaticRuleLoader.Load(fixture.Data, fixture.Workspace);
        Assert.Equal("global-A\n\nglobal-z\n\nroot\n\nworkspace-a\n\nworkspace-z", rules.Text);
        Assert.False(rules.Truncated);
    }

    [Fact]
    public void BudgetKeepsLaterRulesAndDoesNotSplitSurrogatePairs()
    {
        using var fixture = new RuleFixture();
        fixture.WriteData("customizations/rules/g.md", "GLOB");
        fixture.WriteWorkspace("AGENTS.md", "ROOT");
        fixture.WriteWorkspace(".janus/rules/a.md", "AAAA");
        fixture.WriteWorkspace(".janus/rules/z.md", "ZZ");
        var limited = StaticRuleLoader.Load(fixture.Data, fixture.Workspace, 12);
        Assert.Equal("RO\n\nAAAA\n\nZZ", limited.Text);
        Assert.True(limited.Truncated);

        File.Delete(Path.Combine(fixture.Data, "customizations", "rules", "g.md"));
        File.Delete(Path.Combine(fixture.Workspace, "AGENTS.md"));
        fixture.WriteWorkspace(".janus/rules/a.md", "AB");
        fixture.WriteWorkspace(".janus/rules/z.md", "CD");
        var exact = StaticRuleLoader.Load(fixture.Data, fixture.Workspace, 6);
        Assert.Equal("AB\n\nCD", exact.Text);
        Assert.False(exact.Truncated);

        fixture.WriteWorkspace(".janus/rules/z.md", "A\U0001F600" + new string('x', 100_000));
        var unicode = StaticRuleLoader.Load(fixture.Data, fixture.Workspace, 2);
        Assert.Equal("A", unicode.Text);
        Assert.True(unicode.Truncated);
    }

    [Fact]
    public void RejectsLinksOutsideWorkspaceAndGlobalRulesDirectory()
    {
        using var fixture = new RuleFixture();
        var outside = Path.Combine(fixture.Root, "outside");
        Directory.CreateDirectory(Path.Combine(outside, "rules"));
        File.WriteAllText(Path.Combine(outside, "rules", "escape.md"), "OUTSIDE-DIRECTORY");
        File.WriteAllText(Path.Combine(outside, "secret.md"), "OUTSIDE-FILE");
        fixture.WriteData("customizations/rules/g.md", "GLOBAL");
        fixture.WriteData("secret.md", "DATA-SECRET");
        fixture.WriteWorkspace("AGENTS.md", "ROOT");

        var link = Path.Combine(fixture.Workspace, ".janus");
        CreateDirectoryLink(link, outside);
        try
        {
            Assert.Equal("GLOBAL\n\nROOT", StaticRuleLoader.Load(fixture.Data, fixture.Workspace).Text);
        }
        finally
        {
            Directory.Delete(link);
        }

        fixture.WriteWorkspace(".janus/rules/valid.md", "WORKSPACE");
        File.Delete(Path.Combine(fixture.Workspace, "AGENTS.md"));
        var workspaceLink = Path.Combine(fixture.Workspace, "AGENTS.md");
        var globalLink = Path.Combine(fixture.Data, "customizations", "rules", "escape.md");
        try
        {
            try
            {
                File.CreateSymbolicLink(workspaceLink, Path.Combine(outside, "secret.md"));
                Assert.Equal("GLOBAL\n\nWORKSPACE", StaticRuleLoader.Load(fixture.Data, fixture.Workspace).Text);
                File.CreateSymbolicLink(globalLink, Path.Combine(fixture.Data, "secret.md"));
                Assert.Equal("GLOBAL\n\nWORKSPACE", StaticRuleLoader.Load(fixture.Data, fixture.Workspace).Text);
                output.WriteLine("Workspace and global file symlink containment checked.");
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
            {
                output.WriteLine("File symlink creation unavailable; directory junction containment was tested.");
            }
            catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 1314)
            {
                output.WriteLine("File symlink creation unavailable; directory junction containment was tested.");
            }
        }
        finally
        {
            File.Delete(workspaceLink);
            File.Delete(globalLink);
        }

        Assert.Equal("GLOBAL\n\nWORKSPACE", StaticRuleLoader.Load(fixture.Data, fixture.Workspace).Text);
    }

    private static void CreateDirectoryLink(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        var start = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c mklink /J \"" + link + "\" \"" + target + "\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start mklink.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(stdout + stderr);
        }
    }

    private sealed class RuleFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "janus-rules-" + Guid.NewGuid().ToString("N"));
        public string Data => Path.Combine(Root, "data");
        public string Workspace => Path.Combine(Root, "workspace");

        public RuleFixture()
        {
            Directory.CreateDirectory(Data);
            Directory.CreateDirectory(Workspace);
        }

        public void WriteData(string relative, string text) => Write(Data, relative, text);
        public void WriteWorkspace(string relative, string text) => Write(Workspace, relative, text);

        private static void Write(string root, string relative, string text)
        {
            var path = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
