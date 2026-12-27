using System.Runtime.CompilerServices;

// These assemblies run in dedicated testhost processes. Tests that exercise
// environment discovery opt into their own fixtures after module startup.
internal static class IsolateMcp
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        foreach (var key in new[] { "JANUS_MCP_COMMAND", "JANUS_MCP_ARGS", "JANUS_MCP_COMMAND_2", "JANUS_MCP_ARGS_2" })
            Environment.SetEnvironmentVariable(key, null);
    }
}
