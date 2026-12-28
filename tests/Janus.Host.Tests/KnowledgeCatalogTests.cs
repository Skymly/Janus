using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Janus.Host;
using Janus.Runtime;
using Janus.Tests.Shared;

namespace Janus.Host.Tests;

public class KnowledgeCatalogTests
{
    [Fact]
    public void FullMemoryDirectoryCanBeUpdatedButCannotBeMadeInvisibleByCreatingANote()
    {
        using var f = new KnowledgeFixture();
        for (int i = 0; i < 127; i++) f.Local($"memory/n{i}.md", "existing");
        var access = f.Build().Snapshot.Access!;
        access.WriteMemory("workspace", "last", "created", null, CancellationToken.None);
        Assert.Throws<InvalidOperationException>(() => access.WriteMemory("workspace", "excess", "no", null, CancellationToken.None));
        access.WriteMemory("workspace", "last", "updated", null, CancellationToken.None);
        var next = f.Build().Snapshot.Access!;
        Assert.Equal("updated", next.ReadMemory("workspace/last").Text);
        Assert.Equal("existing", next.ReadMemory("workspace/n0").Text);
        Assert.False(File.Exists(Path.Combine(f.Workspace, ".janus/memory/excess.md")));
    }

    [Fact]
    public void IndexContainsOnlyMetadataAndResolvesWorkspaceSkillNamesFirst()
    {
        using var f = new KnowledgeFixture();
        f.Global("skills/review/SKILL.md", Skill("review", "Global review", "GLOBAL-BODY"));
        f.Local("skills/review/SKILL.md", Skill("review", "Workspace review", "LOCAL-BODY"));
        f.Local("skills/cowork/SKILL.md", Skill("cowork", "Other mode", "OTHER-BODY", "modes: [cowork]\n"));
        f.Global("memory/preferences.md", "# Preferences\nGLOBAL-MEMORY-BODY");
        f.Local("memory/preferences.md", "# Project preferences\nLOCAL-MEMORY-BODY");
        var (discovery, snapshot) = f.Build();
        Assert.Equal(3, discovery.Skills.Length);
        Assert.Equal(2, discovery.Memories.Length);
        Assert.False(discovery.Skills.Single(s => s.Name == "cowork").Applicable);
        Assert.Contains("Global review", snapshot.IndexText);
        Assert.Contains("Workspace review", snapshot.IndexText);
        Assert.DoesNotContain("Other mode", snapshot.IndexText);
        Assert.DoesNotContain("BODY", snapshot.IndexText);
        static IEnumerable<string> Fields(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Object => value.EnumerateObject().SelectMany(p => Fields(p.Value).Prepend(p.Name)),
            JsonValueKind.Array => value.EnumerateArray().SelectMany(Fields),
            JsonValueKind.String => [value.GetString()!],
            _ => []
        };
        var fields = Fields(JsonSerializer.SerializeToElement(discovery)).ToArray();
        Assert.Contains(Fields(JsonSerializer.SerializeToElement(new { path = f.Data })), p => p.Contains(f.Root));
        Assert.Contains(fields, p => p.Contains("Global review"));
        Assert.DoesNotContain(fields, p => p.Contains("BODY") || p.Contains(f.Root, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("LOCAL-BODY", snapshot.Access!.LoadSkill("review").Text);
        Assert.Equal("GLOBAL-BODY", snapshot.Access.LoadSkill("global/review").Text);
        Assert.Throws<InvalidOperationException>(() => snapshot.Access.LoadSkill("cowork"));
        Assert.Contains("GLOBAL-MEMORY-BODY", snapshot.Access.ReadMemory("global/preferences").Text);
        Assert.Contains("LOCAL-MEMORY-BODY", snapshot.Access.ReadMemory("workspace/preferences").Text);
    }

    [Fact]
    public void DuplicateNamesRequireQualifiedIdsWithinThePreferredScope()
    {
        using var f = new KnowledgeFixture();
        f.Local("skills/a/SKILL.md", Skill("review", "first", "A"));
        f.Local("skills/b/SKILL.md", Skill("review", "second", "B"));
        var access = f.Build().Snapshot.Access!;
        Assert.Throws<InvalidOperationException>(() => access.LoadSkill("review"));
        Assert.Equal("A", access.LoadSkill("workspace/a").Text);
        Assert.Equal("B", access.LoadSkill("workspace/b").Text);
    }

    [Fact]
    public void MetadataSupportsFoldedDescriptionsAndBothListForms()
    {
        var metadata = CustomizationMarkdown.Parse("---\r\nname: 'review'\r\ndescription: >-\r\n  First line\r\n  second line\r\nmodes:\r\n  - coding\r\n  - cowork\r\n---\r\nBODY", skill: true);
        Assert.Equal("First line second line", metadata.Description);
        Assert.Equal(new[] { "coding", "cowork" }, metadata.Modes);
        Assert.Equal("BODY", metadata.Body);
        Assert.Equal(new[] { "src/**/*.cs", "*.md" }, CustomizationMarkdown.Parse("---\npaths: ['src/**/*.cs', '*.md']\n---\nRULE", skill: false).Paths);
    }

    [Theory]
    [InlineData("name: review\nname: twice\ndescription: Review")]
    [InlineData("name: ../escape\ndescription: Review")]
    [InlineData("name: review")]
    [InlineData("name: review\ndescription: [a,b]")]
    [InlineData("name: review\ndescription: Review\nmodes: [external]")]
    [InlineData("name: review\ndescription: Review\nunknown: true")]
    [InlineData("name: review\ndescription: \"unclosed")]
    public void InvalidSkillMetadataIsIsolated(string header)
    {
        using var f = new KnowledgeFixture();
        f.Local("skills/broken/SKILL.md", "---\n" + header + "\n---\nBAD");
        f.Local("skills/good/SKILL.md", Skill("good", "Valid", "GOOD"));
        var (discovery, snapshot) = f.Build();
        Assert.Equal("good", Assert.Single(discovery.Skills).Name);
        Assert.Single(discovery.Diagnostics);
        Assert.Equal("GOOD", snapshot.Access!.LoadSkill("good").Text);
    }

    [Fact]
    public void OversizedInvalidUtf8AndMissingPackagesAreDiagnosedWithoutBodies()
    {
        using var f = new KnowledgeFixture();
        f.Local("skills/huge/SKILL.md", Skill("huge", "Huge", new string('x', 70_000)));
        f.Local("skills/invalid/SKILL.md", "x");
        File.WriteAllBytes(Path.Combine(f.Workspace, ".janus/skills/invalid/SKILL.md"), [0xff, 0xfe, 0xff]);
        Directory.CreateDirectory(Path.Combine(f.Workspace, ".janus/skills/missing"));
        f.Local("memory/huge.md", new string('m', 70_000));
        f.Local("memory/nested/hidden.md", "HIDDEN");
        var (discovery, snapshot) = f.Build();
        Assert.Empty(discovery.Skills);
        Assert.Empty(discovery.Memories);
        Assert.Equal(4, discovery.Diagnostics.Length);
        Assert.DoesNotContain("HIDDEN", snapshot.IndexText);
    }

    [Fact]
    public void IndexAndDirectoryEnumerationAreBoundedAndDeterministic()
    {
        using var f = new KnowledgeFixture();
        for (var i = 0; i < 70; i++) f.Local($"skills/s{i:D3}/SKILL.md", Skill($"s{i:D3}", new string('d', 600), "BODY"));
        var first = f.Build();
        Assert.True(first.Discovery.IndexTruncated);
        Assert.True(Encoding.UTF8.GetByteCount(first.Snapshot.IndexText) <= 2048 * 4);
        Assert.Equal(first.Snapshot.IndexText, f.Build().Snapshot.IndexText);
        Assert.Equal("BODY", first.Snapshot.Access!.LoadSkill("workspace/s069").Text);
        for (var i = 70; i < 129; i++) f.Local($"skills/s{i:D3}/SKILL.md", Skill($"s{i:D3}", "Skill", "BODY"));
        var over = f.Build().Discovery;
        Assert.Empty(over.Skills);
        Assert.Contains(over.Diagnostics, d => d.Message.Contains("128 entries"));
    }

    [Fact]
    public void SkillResourcesRequireLoadingAndStayWithinTheirPackage()
    {
        using var f = new KnowledgeFixture();
        f.Local("skills/review/SKILL.md", Skill("review", "Review", "Read references/guide.md"));
        f.Local("skills/review/references/guide.md", "GUIDE");
        f.Local("skills/review/scripts/test.ps1", "throw 'must never execute'");
        f.Local("skills/other/private.md", "PRIVATE");
        var access = f.Build().Snapshot.Access!;
        Assert.Throws<InvalidOperationException>(() => access.ReadSkillResource("review", "references/guide.md"));
        access.LoadSkill("review");
        Assert.Equal("GUIDE", access.ReadSkillResource("review", "references/guide.md").Text);
        Assert.Equal("workspace/review/references/guide.md", access.ReadSkillResource("review", "references/./guide.md").Id);
        Assert.Contains("must never execute", access.ReadSkillResource("review", "scripts/test.ps1").Text);
        Assert.Throws<InvalidOperationException>(() => access.ReadSkillResource("review", "../other/private.md"));
        Assert.Throws<InvalidOperationException>(() => access.ReadSkillResource("review", Path.Combine(f.Workspace, "private.md")));
    }

    [Fact]
    public void DirectoryLinksCannotExposeOutsidePackagesMemoryOrRules()
    {
        using var f = new KnowledgeFixture();
        var outside = Path.Combine(f.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "SKILL.md"), Skill("escape", "Escape", "OUTSIDE"));
        File.WriteAllText(Path.Combine(outside, "note.md"), "OUTSIDE");
        f.Local("skills/good/SKILL.md", Skill("good", "Good", "GOOD"));
        var links = new[]
        {
            (Path.Combine(f.Workspace, ".janus/skills/escape"), outside),
            (Path.Combine(f.Workspace, ".janus/memory"), outside),
            (Path.Combine(f.Workspace, ".janus/rules"), outside),
            (Path.Combine(f.Workspace, ".janus/skills/good/references"), outside)
        };
        try
        {
            foreach (var (link, target) in links) Link(link, target);
            var (discovery, snapshot) = f.Build();
            Assert.Equal("good", Assert.Single(discovery.Skills).Name);
            Assert.Empty(discovery.Memories);
            Assert.Empty(discovery.PathRules);
            Assert.Equal(3, discovery.Diagnostics.Length);
            var access = snapshot.Access!;
            access.LoadSkill("good");
            Assert.Throws<InvalidOperationException>(() => access.ReadSkillResource("good", "references/note.md"));
            Assert.Throws<InvalidOperationException>(() => access.WriteMemory("workspace", "note", "WRITE", null, CancellationToken.None));
            Assert.Equal("OUTSIDE", File.ReadAllText(Path.Combine(outside, "note.md")));
        }
        finally { foreach (var (link, _) in links.Reverse()) if (Directory.Exists(link)) Directory.Delete(link); }
    }

    [Fact]
    public void MemorySearchIsScopedBoundedAndFrozenPerTurn()
    {
        using var f = new KnowledgeFixture();
        f.Global("memory/preferences.md", "# Preferences\nCafé preference GLOBAL-OLD");
        f.Local("memory/preferences.md", "# Project\nCafé preference LOCAL-OLD");
        var old = f.Build().Snapshot.Access!;
        f.Local("memory/preferences.md", "LOCAL-NEW");
        Assert.Contains("LOCAL-OLD", old.ReadMemory("workspace/preferences").Text);
        Assert.Equal(2, old.SearchMemory("CAFÉ", "all").Count);
        Assert.Equal("global/preferences", Assert.Single(old.SearchMemory("café", "global")).Id);
        Assert.Equal("workspace/preferences", Assert.Single(old.SearchMemory("café", "workspace")).Id);
        Assert.Throws<InvalidOperationException>(() => old.SearchMemory("", "all"));
        Assert.Throws<InvalidOperationException>(() => old.SearchMemory("café", "invalid"));
        Assert.Throws<InvalidOperationException>(() => old.ReadMemory("preferences"));
        Assert.Equal("LOCAL-NEW", f.Build().Snapshot.Access!.ReadMemory("workspace/preferences").Text);
        for (var i = 0; i < 15; i++) f.Local($"memory/search{i:D2}.md", "needle" + new string('x', 4000));
        Assert.Equal(10, f.Build().Snapshot.Access!.SearchMemory("needle", "all").Count);
        Assert.All(f.Build().Snapshot.Access!.SearchMemory("needle", "all"), match => Assert.True(Encoding.UTF8.GetByteCount(match.Excerpt) <= 80 * 4));
    }

    [Fact]
    public void MemoryWritesAreAtomicConflictCheckedAndVisibleAcrossSessionsAndLayers()
    {
        using var f = new KnowledgeFixture();
        f.Local("memory/lesson.md", "BEFORE");
        var first = f.Build().Snapshot.Access!;
        var stale = f.Build().Snapshot.Access!;
        var version = first.ReadMemory("workspace/lesson").Version;
        var written = first.WriteMemory("workspace", "lesson", "AFTER", version, CancellationToken.None);
        Assert.Equal("AFTER", first.ReadMemory(written.Id).Text);
        Assert.Equal(written.Version, first.ReadMemory(written.Id).Version);
        Assert.Throws<InvalidOperationException>(() => stale.WriteMemory("workspace", "lesson", "LOST UPDATE", null, CancellationToken.None));
        first.WriteMemory("workspace", "lesson", "LATEST", null, CancellationToken.None);
        first.WriteMemory("global", "lesson", "GLOBAL", null, CancellationToken.None);
        var next = f.Build().Snapshot.Access!;
        Assert.Equal("LATEST", next.ReadMemory("workspace/lesson").Text);
        Assert.Equal("GLOBAL", next.ReadMemory("global/lesson").Text);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(f.Workspace, ".janus/memory"), "*.tmp"));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => first.WriteMemory("workspace", "cancelled", "NEVER", null, cancelled.Token));
        Assert.False(File.Exists(Path.Combine(f.Workspace, ".janus/memory/cancelled.md")));
    }

    [Theory]
    [InlineData("../escape", "safe")]
    [InlineData("file.md", "safe")]
    [InlineData("file.MD", "safe")]
    [InlineData("valid", "api_key: private-credential")]
    [InlineData("valid", "-----BEGIN PRIVATE KEY-----")]
    [InlineData("valid", "{\"password\":\"private-credential\"}")]
    public void MemoryRejectsUnsafeNamesAndCredentialMaterial(string name, string text)
    {
        using var f = new KnowledgeFixture();
        Assert.Throws<InvalidOperationException>(() => f.Build().Snapshot.Access!.WriteMemory("workspace", name, text, null, CancellationToken.None));
        Assert.False(Directory.Exists(Path.Combine(f.Workspace, ".janus/memory")));
    }

    [Theory]
    [InlineData("ask")]
    [InlineData("plan")]
    public void ReadOnlyWorkModesCannotWriteEitherMemoryLayer(string workMode)
    {
        using var f = new KnowledgeFixture();
        f.Global("memory/note.md", "READ");
        var access = f.Build(workMode: workMode).Snapshot.Access!;
        Assert.Equal("READ", access.ReadMemory("global/note").Text);
        foreach (var scope in new[] { "global", "workspace" })
            Assert.Throws<InvalidOperationException>(() => access.WriteMemory(scope, "note", "WRITE", null, CancellationToken.None));
    }

    [Fact]
    public void DynamicRulesAreExcludedFromStaticInjectionAndMatchFrozenPathsInScopeOrder()
    {
        using var f = new KnowledgeFixture();
        f.Global("rules/00-global.md", "---\npaths: [\"src/**\"]\n---\nGLOBAL");
        f.Local("rules/10-local.md", "---\npaths: [\"src/**/*.cs\", \"*.md\"]\n---\nLOCAL");
        f.Local("rules/20-other.md", "---\npaths: [\"src/**\"]\nmodes: [cowork]\n---\nOTHER");
        f.Local("rules/30-broken.md", "---\npaths: [\"../escape\"]\n---\nBROKEN");
        f.Local("rules/40-static.md", "STATIC");
        f.Local("rules/50-malformed.md", "---\n paths: [src/**]\n---\nMALFORMED");
        f.Local("rules/60-oversized-header.md", "---\n" + new string('x', 9000) + "\npaths: [src/**]\n---\nHIDDEN");
        Assert.Equal("STATIC", StaticRuleLoader.Load(f.Data, f.Workspace).Text);
        var (discovery, snapshot) = f.Build();
        Assert.Equal(3, discovery.PathRules.Length);
        Assert.Equal(3, discovery.Diagnostics.Length);
        Assert.DoesNotContain("GLOBAL", snapshot.IndexText);
        var access = snapshot.Access!;
        Assert.Equal(new[] { "GLOBAL", "LOCAL" }, access.PathRules("src/Foo.cs").Select(rule => rule.Text));
        Assert.Equal(new[] { "LOCAL" }, access.PathRules("README.md").Select(rule => rule.Text));
        Assert.Empty(access.PathRules("tests/Foo.cs"));
        Assert.Throws<InvalidOperationException>(() => access.PathRules("../outside.cs"));
        f.Local("rules/10-local.md", "---\npaths: [\"src/**\"]\n---\nCHANGED");
        Assert.Contains(access.PathRules("src/Foo.cs"), rule => rule.Text == "LOCAL");
        Assert.Contains(f.Build().Snapshot.Access!.PathRules("src/Foo.cs"), rule => rule.Text == "CHANGED");
    }

    [Theory]
    [InlineData("src/**/*.cs", "src/Foo.cs", true)]
    [InlineData("src/**/*.cs", "src/nested/Foo.cs", true)]
    [InlineData("src/*.cs", "src/nested/Foo.cs", false)]
    [InlineData("**/test?.md", "test1.md", true)]
    [InlineData("**/test?.md", "docs/test1.md", true)]
    [InlineData("**/test?.md", "test12.md", false)]
    [InlineData("*.md", "docs/readme.md", false)]
    [InlineData("src/**", "other/src/test.cs", false)]
    public void PathGlobsHaveAnchoredBoundedSemantics(string pattern, string path, bool expected) => Assert.Equal(expected, PathGlob.Matches(pattern, path));

    [Theory]
    [InlineData("../escape")]
    [InlineData("/absolute")]
    [InlineData("\\absolute")]
    [InlineData("C:/absolute")]
    [InlineData("!negated")]
    [InlineData("src/[ab].cs")]
    [InlineData("src/{a,b}.cs")]
    public void UnsupportedPathPatternsAreRejected(string pattern) => Assert.Throws<InvalidDataException>(() => PathGlob.Validate(pattern));

    [Fact]
    public void ExternalModeReportsMetadataButReceivesNoRuntimeAccess()
    {
        using var f = new KnowledgeFixture();
        f.Local("skills/review/SKILL.md", Skill("review", "Review", "BODY"));
        f.Global("memory/note.md", "MEMORY");
        var (discovery, snapshot) = f.Build(mode: "external");
        Assert.False(discovery.RuntimeSupported);
        Assert.False(Assert.Single(discovery.Skills).Applicable);
        Assert.Single(discovery.Memories);
        Assert.Same(CustomizationSnapshot.Empty, snapshot);
    }

    internal static string Skill(string name, string description, string body, string extra = "") => $"---\nname: {name}\ndescription: {description}\n{extra}---\n{body}";

    internal static void Link(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(link, target); return; }
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }
}

internal sealed class KnowledgeFixture : IDisposable, IAsyncDisposable
{
    internal string Root { get; } = Path.Combine(Path.GetTempPath(), "janus-knowledge-" + Guid.NewGuid().ToString("N"));
    internal string Data => Path.Combine(Root, "data");
    internal string Workspace => Path.Combine(Root, "workspace");
    internal KnowledgeFixture() { Directory.CreateDirectory(Data); Directory.CreateDirectory(Workspace); }
    internal void Global(string path, string text) => Write(Data, "customizations/" + path, text);
    internal void Local(string path, string text) => Write(Workspace, ".janus/" + path, text);
    internal (KnowledgeDiscovery Discovery, CustomizationSnapshot Snapshot) Build(string mode = "coding", string workMode = "code") =>
        new KnowledgeCatalog(Data).Build(Workspace, mode, workMode);
    private static void Write(string root, string path, string text)
    {
        var full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text, new UTF8Encoding(false));
    }
    public void Dispose() => Directory.Delete(Root, recursive: true);
    // A Windows child process can briefly retain its working directory after exit.
    public ValueTask DisposeAsync() => new(McpTestDirectory.DeleteAsync(Root));
}
