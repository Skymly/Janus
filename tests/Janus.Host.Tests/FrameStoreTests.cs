using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Janus.Ahp;
using Janus.Runtime;
using SkiaSharp;

namespace Janus.Host.Tests;

public class FrameStoreTests
{
    private static byte[] Pixels(bool alternate = false)
    {
        using var bitmap = new SKBitmap(10,20);
        bitmap.Erase(alternate ? SKColors.Blue : SKColors.Red);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png,100);
        return data.ToArray();
    }

    private static FrameEvidence Frame(byte[] bytes) => new("field","light","visible","visible?",1,10,20,
        Convert.ToHexString(SHA256.HashData(bytes)),DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),"local","unknown");

    [Fact]
    public async Task ConcurrentCapturesHaveImmutableIdsAndBoundedRetention()
    {
        using var files = new KnowledgeFixture();
        var store = new FrameStore(files.Data);
        var bytes = Pixels();
        var entries = await Task.WhenAll(Enumerable.Range(0,12).Select(_ =>
            Task.Run(()=>store.Save("t","u",bytes))));
        var ids = entries.OfType<string>().ToList();
        Assert.Equal(8,ids.Distinct().Count());
        Assert.Equal(8,ids.Count);
        Assert.Null(store.Save("t","v",bytes[..^1]));
        Assert.Null(store.Save("t","v",new byte[ImagePrompt.ByteLimit+1]));
        Assert.Null(new FrameStore(files.Data,maxBytes:bytes.Length*8).Save("other","turn",bytes));
        var frame = Frame(bytes) with { ArtifactId=ids[0] };
        var reader = new FrameStore(files.Data);
        Assert.Equal(bytes,reader.Read("t","u",frame));
        Assert.Null(reader.Read("t","v",frame));
        Assert.Null(reader.Read("other","u",frame));
        Assert.Null(reader.Read("t","u",frame with { ArtifactId="../"+ids[0] }));
        Assert.Null(reader.Read("t","u",frame with { Width=11 }));
        Assert.Null(reader.Read("t","u",frame with { CapturedUtcMs=1 }));
        var path = Directory.GetFiles(files.Data,ids[0]+".png",SearchOption.AllDirectories).Single();
        var alternate = Pixels(true);
        File.WriteAllBytes(path,alternate);
        Assert.Equal(alternate,reader.Read("t","u",Frame(alternate) with { ArtifactId=ids[0] }));
        Assert.Null(reader.Read("t","u",frame));
        File.WriteAllBytes(path,bytes[..^2]);
        Assert.Null(reader.Read("t","u",frame));
        File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-31));
        Assert.NotNull(store.Save("t","u",bytes));
        Assert.False(File.Exists(path));
        Assert.Null(reader.Read("t","u",frame));
        Assert.Equal(bytes,reader.Read("t","u",frame with { ArtifactId=ids[1] }));
    }

    [Fact]
    public void UnwritableOrLinkedStorageCannotRedirectReadsOrWrites()
    {
        using var files = new KnowledgeFixture();
        var root = Path.Combine(files.Data,"accepted-frames");
        var store = new FrameStore(files.Data);
        var bytes = Pixels();
        File.WriteAllText(root,"occupied");
        Assert.Null(store.Save("t","u",bytes));
        File.Delete(root);
        var id = store.Save("t","u",bytes);
        Assert.NotNull(id);
        var path = Directory.GetFiles(root,"*.png",SearchOption.AllDirectories).Single();
        File.Move(path,Path.Combine(files.Workspace,"copy.png"));
        Assert.Null(store.Read("t","u",Frame(bytes) with { ArtifactId=id }));
        // Use a junction on Windows; creating symbolic links may require elevation.
        var dir = Path.GetDirectoryName(path)!;
        Directory.Move(dir,dir+"-original");
        if (OperatingSystem.IsWindows())
        {
            using var process = System.Diagnostics.Process.Start("cmd.exe",$"/d /c mklink /J \"{dir}\" \"{files.Workspace}\"")!;
            process.WaitForExit();
            Assert.Equal(0,process.ExitCode);
        }
        else Directory.CreateSymbolicLink(dir,files.Workspace);
        File.WriteAllBytes(path,bytes);
        Assert.Null(store.Read("t","u",Frame(bytes) with { ArtifactId=id }));
        Assert.Null(store.Save("t","u",bytes));
        Assert.Equal(2,Directory.GetFiles(files.Workspace).Length);
    }

    private sealed class Recorder(byte[] bytes) : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request,ApprovalGate approvals,
            SteerMailbox mailbox,[EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            var frame = Frame(bytes) with { ArtifactId=request.SaveFrame!(bytes) };
            yield return new ToolCallEvent(request.SessionId,request.TurnId,"op:test:frame",
                CheckResult.Server,"Frame",JsonSerializer.Serialize(frame),CommandExecutionStatus.Completed,frame.Summary);
            yield return new TurnCompletedEvent(request.SessionId,request.TurnId);
        }
    }

    [Fact]
    public async Task OnlyTheOriginalTurnCanRetrieveBytesAfterRestartOverAuthenticatedAhp()
    {
        using var files = new KnowledgeFixture();
        var bytes = Pixels();
        string thread,turn,id;
        await using (var host = new JanusHost(files.Data,new Recorder(bytes)))
        {
            thread = host.CreateSession("Demo",files.Workspace);
            Assert.True(host.TryStartTurn(thread,"render",out var error),error);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (host.IsTurnActive(thread)) await Task.Delay(10,stop.Token);
            var original = host.FindSession(thread)!.Turns.Single();
            turn = original.Id;
            var item = original.Items.OfType<Item.ToolCall>().Single(t=>t.name=="Frame");
            id = JsonSerializer.Deserialize<FrameEvidence>(item.arguments)!.ArtifactId!;
            Assert.NotNull(id);
        }
        var log = File.ReadAllText(Path.Combine(files.Data,"rollout.jsonl"));
        Assert.DoesNotContain(Convert.ToBase64String(bytes),log);
        Assert.DoesNotContain("accepted-frames",log);
        using var socket = new TcpListener(IPAddress.Loopback,0);
        socket.Start();
        int port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        await using var owner = await LocalAhp.ListenAsync(files.Data,new ScriptedTurnEngine(),port);
        await using var attached = await LocalAhp.ListenOrAttachAsync(files.Data,new ScriptedTurnEngine(),port);
        var client = attached.Client;
        Assert.Equal(bytes,client.ReadFrame(thread,turn,id));
        var fork = client.ForkSession(thread,turn,out var reason);
        Assert.True(fork != null,reason);
        Assert.Null(client.ReadFrame(fork,turn,id));
        Assert.Null(client.ReadFrame(thread,turn,"../"+id));
        Assert.Null(client.ReadFrame(thread,"other",id));
        Assert.True(client.RollbackSession(thread,1,out reason),reason);
        Assert.Null(client.ReadFrame(thread,turn,id));
    }
}
