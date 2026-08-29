using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class McpCatalogTests
{
    [Fact]
    public void FunctionNameKeepsEnvEchoAndPrefixesEnv2()
    {
        var echo = new McpTool("echo", "Echo");
        Assert.Equal("mcp_echo", McpCatalog.FunctionName(new EchoMcpClient("env"), echo));
        Assert.Equal("mcp_env2_echo", McpCatalog.FunctionName(new EchoMcpClient("env2"), echo));
    }

    [Fact]
    public async Task BindAsyncListsBothServers()
    {
        var bindings = await McpCatalog.BindAsync(
            [new EchoMcpClient("env"), new EchoMcpClient("env2")],
            CancellationToken.None);
        Assert.Equal(["mcp_echo", "mcp_env2_echo"], bindings.Select(binding => binding.FunctionName).ToArray());
        Assert.Equal(["env", "env2"], bindings.Select(binding => binding.Server).ToArray());
    }

    [Fact]
    public async Task CallAsyncRoutesByServerName()
    {
        IReadOnlyList<IMcpClient> clients = [new EchoMcpClient("env"), new EchoMcpClient("env2")];
        Assert.Equal("from-env", await McpCatalog.CallAsync(clients, "env", "echo", "from-env", CancellationToken.None));
        Assert.Equal("from-env2", await McpCatalog.CallAsync(clients, "env2", "echo", "from-env2", CancellationToken.None));
    }
}
