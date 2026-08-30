using Janus.Tests.Shared;

namespace Janus.Protocols.Acp.Tests;

public class AcpMcpProcessLeakTests
{
    [Fact]
    public async Task SessionCloseKillsStdioChild()
    {
        var (command, argList, pidFile) = McpHangCommand.CreateWithArgList();
        int pid;
        await using (var fixture = await AcpPipeFixture.StartAsync())
        {
            await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
            var created = await fixture.RequestAsync("session/new", new
            {
                cwd = fixture.Workspace,
                mcpServers = new object[]
                {
                    new { name = "editor", command, args = argList }
                }
            });

            var sessionId = created["sessionId"]!.GetValue<string>();
            pid = await McpHangCommand.WaitForPidAsync(pidFile);
            Assert.True(McpHangCommand.IsAlive(pid));

            await fixture.RequestAsync("session/close", new { sessionId });
            Assert.False(McpHangCommand.IsAlive(pid));
        }
    }
}
