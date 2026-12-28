using Janus.Protocols.Worker;
using Janus.Runtime;

var pipe = new WorkerPipe(Console.OpenStandardInput(), Console.OpenStandardOutput());
await pipe.SendAsync(Guid.Empty, 0, "Ready", Environment.ProcessId);
var frame = await pipe.ReadAsync();
var identity = frame.Read<Launch>().Start.Identity;
var id = identity.SessionId;
var turn = identity.TurnId;
var old = frame.Epoch - 1;
await pipe.SendAsync<RuntimeEvent>(frame.WorkerId, old, "RuntimeEvent", new TurnCompletedEvent(id, turn), 1);
await pipe.SendAsync<RuntimeEvent>(frame.WorkerId, old, "RuntimeEvent",
    new ApprovalRequestedEvent(id, turn, "old", "old", ApprovalKind.WriteFile, "old"), 2);
await pipe.SendAsync(frame.WorkerId, old, "GrantSource", ApprovalKind.WriteFile, 3);
await pipe.SendAsync(frame.WorkerId, old, "McpList", new { handle = 0 }, 4);
await pipe.SendAsync<RuntimeEvent>(frame.WorkerId, frame.Epoch, "RuntimeEvent",
    new AgentMessageEvent(id, turn, "live", "ready"), 5);
while (true)
{
    var message = await pipe.ReadAsync();
    if (message.Id is > 0 and < 5) return 4;
    // Deliberately ignore Cancel and Shutdown to exercise escalation.
}
