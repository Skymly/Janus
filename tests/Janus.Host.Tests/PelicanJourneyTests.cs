using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Janus.Ahp;
using Janus.Runtime;
using Microsoft.Extensions.AI;
using Xunit.Abstractions;
using Decision = Janus.Runtime.ApprovalDecision;

namespace Janus.Host.Tests;

[Collection("Host recovery")]
public sealed class PelicanJourneyTests(ITestOutputHelper output)
{
    private static int Port()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }

    private static async Task Until(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!predicate()) await Task.Delay(15,timeout.Token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LongTurnAcrossClientsRestartAndRecovery(bool isolated)
    {
        var root = Directory.CreateTempSubdirectory("janus-journey-");
        try
        {
            var ws = root.CreateSubdirectory("work").FullName;
            var data = root.CreateSubdirectory("state").FullName;
            var port = Port();
            var model = new JourneyModel(isolated);
            var intercepted = 0;
            var engine = new CodingLiteTurnEngine(model)
            {
                StartProcess = start =>
                {
                    if (start.FileName == "synthetic-only")
                    {
                        Interlocked.Increment(ref intercepted);
                        return null;
                    }
                    return Process.Start(start);
                }
            };
            string id;
            Turn expected;
            await using (var owner = await LocalAhp.ListenAsync(data,engine,port))
            {
                var host = owner.Client;
                id = host.CreateSession("synthetic",ws,"coding");
                Assert.True(host.SetSessionApprovalPolicy(id,"auto",out var error),error);
                await using var observer = await LocalAhp.ListenOrAttachAsync(data,new ScriptedTurnEngine(),port);
                var other = observer.Client;
                Assert.True(host.TryStartTurn(id,"verify",out error),error);
                Item.Approval? Pending() => other.FindSession(id)?.ActiveTurnOrNull?.Items.OfType<Item.Approval>().FirstOrDefault(a => a.status.IsPending);
                await Until(() => Pending() != null);
                var first = Pending()!.approvalId;
                Assert.True(other.ResolveApproval(id,first,Decision.AcceptForSession));
                await Until(() => Pending() is { } a && a.approvalId != first);
                var danger = Pending()!;
                Assert.Contains("[仅本次]",danger.summary);
                Assert.Equal(0,intercepted);
                Assert.Contains("RunCommand",SessionGrants.live(other.FindSession(id)!));
                Assert.False(host.ResolveApproval(id,danger.approvalId,Decision.AcceptForSession));
                Assert.True(other.ForgetGrantKind(id,"RunCommand",out error),error);
                Assert.Empty(SessionGrants.effective(host.FindSession(id)!));
                Assert.True(host.ResolveApproval(id,danger.approvalId,Decision.Decline));
                await Until(() => Pending() is { } a && a.approvalId != danger.approvalId);
                Assert.Equal(0,intercepted);
                var approve = Pending()!.approvalId;
                Assert.True(other.ResolveApproval(id,approve,Decision.AcceptForTurn));
                Assert.False(host.ResolveApproval(id,approve,Decision.AcceptForSession));
                await Until(() => other.FindSession(id)?.Turns.Last().Status.IsCompleted == true);
                expected = host.FindSession(id)!.Turns.Single();
                Assert.Equal(expected,other.FindSession(id)!.Turns.Single());
                Assert.Empty(SessionGrants.effective(other.FindSession(id)!));
                Assert.Contains(expected.Items.OfType<Item.Approval>(),a => a.status.IsTurnGrant);
                Assert.Contains(expected.Items.OfType<Item.Approval>(),a => a.status.IsAutoApproved);
                Assert.Equal(6,expected.Items.OfType<Item.Plan>().Single().steps.Length);
                Assert.Contains(expected.Items.OfType<Item.CommandExecution>(),c => c.output.Contains("主动停止"));
                Assert.DoesNotContain(expected.Items.OfType<Item.AgentMessage>(),m => m.text.Contains("partial"));
                Assert.Single(expected.Items.OfType<Item.ModelAttempt>(),a => a.phase == "Recovered");
                var summary = expected.Items.OfType<Item.AgentMessage>().Last().text;
                Assert.Contains("bell",summary);
                if (isolated)
                {
                    var drift = expected.Items.OfType<Item.ToolCall>().Where(t => t.name == "InputDrift").ToArray();
                    foreach (var change in drift) output.WriteLine(change.output);
                    Assert.Empty(drift);
                    Assert.DoesNotContain("/foot",summary);
                }
                else Assert.Contains("修改后待复测",summary);
                Assert.Contains("closeup",summary);
                Assert.Equal(isolated ? 1 : 9,expected.Items.OfType<Item.FileChange>().Count(f => f.status.IsApplied));
                Assert.Equal(isolated ? 1 : 0,model.Reminders);
                await using var again = await LocalAhp.ListenOrAttachAsync(data,new ScriptedTurnEngine(),port);
                Assert.Equal(expected,again.Client.FindSession(id)!.Turns.Single());
            }
            var bytes = new FileInfo(Path.Combine(data,"rollout.jsonl")).Length;
            output.WriteLine($"isolated={isolated} bytes={bytes} attempts={model.Calls} reminders={model.Reminders} items={expected.Items.Length} steps={expected.Usage!.Value.Iterations}");
            Assert.Equal(expected.Usage!.Value.Iterations + 1,model.Calls);
            await using var restarted = new JanusHost(data,new CodingLiteTurnEngine(model));
            Assert.Equal(expected,restarted.FindSession(id)!.Turns.Single());
            Assert.Empty(SessionGrants.effective(restarted.FindSession(id)!));
            foreach (var retry in new[]{false,true,false})
            {
                Assert.True(restarted.TryRecoverTurn(id,restarted.FindSession(id)!.Turns.Last().Id,retry,out var error),error);
                await Until(() => restarted.FindActiveTurn(id) == null);
                Assert.Contains("bell",restarted.FindSession(id)!.Turns.Last().Items.OfType<Item.AgentMessage>().Last().text);
            }
            Assert.True(restarted.TryStartTurn(id, GoalProgress.LegacyContinue, out var legacyError), legacyError);
            await Until(() => restarted.FindActiveTurn(id) == null);
            Assert.False(TurnRecovery.Checks(restarted.FindSession(id)!).Open);
            Assert.True(restarted.TryStartTurn(id,"unrelated",out var startError),startError);
            await Until(() => restarted.FindActiveTurn(id) == null);
            Assert.Equal("finish",restarted.FindSession(id)!.Turns.Last().Items.OfType<Item.AgentMessage>().Last().text);
        }
        finally { root.Delete(true); }
    }

    private sealed class JourneyModel(bool isolated) : IChatClient
    {
        public int Calls;
        public int Reminders;
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,[EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var n = ++Calls;
            if (n <= 23) Reminders = messages.Count(m => m.Text.Contains("[Verification]"));
            FunctionCallContent Call(string name, object args) => new($"step{n}",name,
                JsonSerializer.Deserialize<Dictionary<string,object?>>(JsonSerializer.Serialize(args))!);
            var echo = OperatingSystem.IsWindows() ? "cmd.exe /d /c echo " : "/bin/echo ";
            FunctionCallContent Check(string check, string scope, string? baseline = null) =>
                Call("RunCommand",new {command = echo + check, checkId = "scene",scope,expectedChecks = 1,baseline});
            if (n == 18)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant,[new TextContent("partial"),
                    Call("WriteFile",new {path="never",contents="partial"})]);
                throw new HttpIOException(HttpRequestError.ResponseEnded,"synthetic interruption");
            }
            IList<AIContent> parts = n switch
            {
                1 => [Call("WriteFile",new {path="scene.txt",contents="v1"})],
                2 => [Call("RunCommand",new {command=echo+"probe"})],
                3 => [Call("RunProcess",new {executable="synthetic-only",arguments=new[]{"git","reset","--hard","fixture"}})],
                4 => [Check("FAIL bell","wide")],
                5 => [Check("FAIL foot","wide")],
                6 => [Check("FAIL closeup","portrait")],
                7 => [Check("PASS foot","wide","offset")],
                8 => Enumerable.Range(1,6).Select(i => (AIContent)new FunctionCallContent("t"+i,"TaskCreate",
                    new Dictionary<string,object?> {["label"]="item"+i,["id"]="task"+i,["title"]="item"+i})).Append(Check("PASS smoke","desktop")).ToList(),
                >= 9 and <= 16 => [isolated ? Call("WriteTurnFile",new {name=$"p{n}.py",contents="print(1)"})
                    : Call("WriteFile",new {path=$"p{n}.py",contents="print(1)"})],
                >= 17 and <= 22 => [Call("TaskList",new {})],
                23 => [Call("StartBackgroundCommand",new {command=OperatingSystem.IsWindows()
                    ? "powershell.exe -NoProfile -Command Start-Sleep -Seconds 20" : "sleep 20"})],
                24 => [Call("StopBackgroundCommand",new {jobId=Job(messages)})],
                25 => Enumerable.Range(1,6).Select(i => (AIContent)new FunctionCallContent("u"+i,"TaskUpdate",
                    new Dictionary<string,object?> {["status"]="completed",["id"]="task"+i})).ToList(),
                _ => [new TextContent("finish")]
            };
            yield return new ChatResponseUpdate(ChatRole.Assistant,parts);
            await Task.CompletedTask;
        }

        private static string Job(IEnumerable<ChatMessage> messages)
        {
            var text = messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Last().Result!.ToString();
            using var doc = JsonDocument.Parse(text!);
            return doc.RootElement.GetProperty("jobId").GetString()!;
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
