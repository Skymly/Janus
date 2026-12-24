using Janus.Ahp;

namespace Janus.Host;

/// <summary>Local distribution. An attached Host reports its own build during initialize.</summary>
public static class JanusBuildInfo
{
    public static JanusBuild Current { get; } = new(
        AssemblyMeta.Project.Version,
        AssemblyMeta.Project.Configuration,
        GitValue(AssemblyMeta.Git.Commit),
        GitValue(AssemblyMeta.Git.Branch),
        AssemblyMeta.Project.TargetFramework);

    private static string GitValue(string value) => value == "[pending build]" ? "" : value;
}
