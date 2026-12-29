using Janus.Ahp;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host.Tests;

internal static class HostStateBuilder
{
    public static HostState Reduce(params AhpAction[] actions)
    {
        var session = HostStateModule.empty;
        foreach (var action in actions)
        {
            var result = Reducer.reduce(session, action);
            if (result.IsError)
            {
                throw new InvalidOperationException(result.ErrorValue.ToString());
            }

            session = result.ResultValue;
        }

        return session;
    }

    public static HostState WithItems(string queuedText = "", params Item[] items)
    {
        var turn = new Turn("turn2", TurnStatus.Completed, ListModule.OfSeq(items), FSharpOption<string>.None, FSharpOption<TurnUsage>.None, FSharpOption<TurnOrigin>.None);
        var queued = string.IsNullOrEmpty(queuedText)
            ? ListModule.Empty<string>()
            : ListModule.OfSeq(new[] { queuedText });
        var thread = new Janus.Ahp.Session(
            "t1",
            "Demo",
            "ws",
            "coding",
            FSharpOption<string>.None,
            FSharpOption<string>.None,
            FSharpOption<string>.None,
            FSharpOption<string>.None,
            FSharpOption<int>.None,
            FSharpOption<bool>.None,
            false,
            false,
            FSharpOption<string>.None,
            FSharpOption<SubagentRef>.None,
            FSharpOption<long>.None,
            FSharpOption<long>.None,
            ListModule.OfSeq([turn]),
            queued,
            ListModule.Empty<SessionInput>(),
            ListModule.Empty<SessionMcpBinding>(),
            ListModule.Empty<string>());
        return new HostState(
            "default",
            ListModule.OfSeq([thread]),
            ListModule.OfSeq(Array.Empty<Changeset>()),
            ListModule.OfSeq(Array.Empty<Terminal>()),
            MapModule.Empty<string, PagedUsage>(),
            FSharpOption<string>.None);
    }
}
