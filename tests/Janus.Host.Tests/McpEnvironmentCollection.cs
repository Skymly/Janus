namespace Janus.Host.Tests;

// The Host now resolves ENV definitions for every Turn. Environment mutation must
// not overlap unrelated Host tests that take their own MCP snapshots.
[CollectionDefinition("MCP environment", DisableParallelization = true)]
public sealed class McpEnvironmentCollection;
