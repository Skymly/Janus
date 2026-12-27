using Janus.Ahp;

namespace Janus.Host;

/// <summary>Local distribution. An attached Host reports its own build during initialize.</summary>
public static class JanusBuildInfo
{
    public static JanusBuild Current { get; } = new(
        AssemblyMeta.Project.Version,
        AssemblyMeta.Project.Configuration,
        GitValue(AssemblyMeta.Git.Commit),
        BranchName(AssemblyMeta.Git.Branch, AssemblyMeta.Git.Commit),
        AssemblyMeta.Project.TargetFramework);

    internal static string BranchName(string branch, string commit) =>
        branch == "HEAD" || (commit.Length > 0 && string.Equals(branch, commit, StringComparison.OrdinalIgnoreCase))
            ? "detached HEAD" : GitValue(branch);

    private static string GitValue(string value) => value == "[pending build]" ? "" : value;
}
