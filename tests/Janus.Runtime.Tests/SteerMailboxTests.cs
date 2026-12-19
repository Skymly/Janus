using Janus.Runtime;

namespace Janus.Runtime.Tests;

public sealed class SteerMailboxTests
{
    [Fact]
    public void StableInputIdIsDeliveredAtMostOncePerTurn()
    {
        var mailbox = new SteerMailbox();

        mailbox.Post("input-1", "focus on tests");
        mailbox.Post("input-1", "focus on tests");

        Assert.Equal(["focus on tests"], mailbox.Drain());
    }

    [Fact]
    public void TextOnlyMessagesKeepTheirExistingFifoSemantics()
    {
        var mailbox = new SteerMailbox();

        mailbox.Post("first");
        mailbox.Post("second");

        Assert.Equal(["first", "second"], mailbox.Drain());
    }
}
