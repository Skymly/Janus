namespace Janus.Runtime;

/// <summary>Product identity advertised to external services, independent of protocol versions.</summary>
public static class JanusProduct
{
    public static string Name => AssemblyMeta.Project.Product;

    // Keep prerelease labels but don't publish build metadata (e.g. +commit) to peers.
    public static string Version { get; } = AssemblyMeta.Project.Version.Split('+', 2)[0];
    internal static string UserAgent { get; } = $"{Name}/{Version}";
}
