using System.IO.Pipelines;
using System.Reflection;
using Janus.Ahp;
using Janus.Host;

namespace Janus.Protocols.Acp.Tests;

public class InlinePermissionTests
{
    // A fast peer can send the permission response before the write completes.
    private sealed class FastPeer(PipeWriter input) : MemoryStream
    {
        private bool _replied;
        public Task? ReadLoop { get; set; }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_replied)
            {
                _replied = true;
                var reply = """{"jsonrpc":"2.0","id":1,"result":{"outcome":{"outcome":"cancelled"}}}""" + "\n";
                input.WriteAsync(System.Text.Encoding.UTF8.GetBytes(reply), cancellationToken).AsTask().GetAwaiter().GetResult();
                input.Complete();
                // The peer has processed the response before control returns to the publisher.
                ReadLoop!.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            }
            return base.WriteAsync(buffer, cancellationToken);
        }
    }

    public class EventClient : DispatchProxy
    {
        private EventHandler<Janus.Ahp.Action>? _handler;
        private int _publisher;
        public TaskCompletionSource<bool> Reentered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Publish()
        {
            var pending = Item.NewApproval("item", "approval", "command", "fixture", ApprovalStatus.Pending);
            _publisher = Environment.CurrentManagedThreadId;
            try { _handler!(this, Janus.Ahp.Action.NewItemUpserted("t", "turn", pending)); }
            finally { _publisher = 0; }
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == "add_ActionApplied") _handler = (EventHandler<Janus.Ahp.Action>)args![0]!;
            if (method.Name == nameof(IAhpClient.ResolveApproval))
            {
                Reentered.SetResult(_publisher == Environment.CurrentManagedThreadId);
                return true;
            }
            return null;
        }
    }

    [Fact]
    public async Task ImmediatePermissionReplyNeverReentersThePublishingHostGate()
    {
        var client = DispatchProxy.Create<IAhpClient, EventClient>();
        var events = (EventClient)client;
        using var agent = new AcpAgent(client);
        var input = new Pipe(new PipeOptions(readerScheduler: PipeScheduler.Inline, useSynchronizationContext: false));
        using var output = new FastPeer(input.Writer);
        var run = agent.RunAsync(input.Reader.AsStream(), output, CancellationToken.None);
        output.ReadLoop = run;
        events.Publish();
        await run;
        Assert.False(await events.Reentered.Task.WaitAsync(TimeSpan.FromSeconds(3)));
    }
}
