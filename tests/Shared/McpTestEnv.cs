namespace Janus.Tests.Shared;

/// <summary>Serializes JANUS_MCP_* env mutations across test assemblies.</summary>
public static class McpTestEnv
{
    public static readonly SemaphoreSlim Gate = new(1, 1);
}
