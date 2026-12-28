using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Janus.Host;

internal sealed class GatewayReceipts
{
    private sealed record Entry(byte[] Fingerprint, long Created, Lazy<object> Result);
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly Queue<Guid> _order = new();

    internal static bool Supports(string method) => method is AhpMethods.SessionCreate or AhpMethods.TurnStart
        or AhpMethods.TurnQueue or AhpMethods.TurnSteer or AhpMethods.ApprovalResolve;

    internal object Execute(Guid instance, string method, JsonObject args, Func<object> dispatch)
    {
        if (!Guid.TryParse(args["instanceId"]?.ToString(), out var expected) || expected != instance ||
            !Guid.TryParse(args["requestKey"]?.ToString(), out var key) || key == Guid.Empty)
            return OkResult.Fail("Invalid request identity.", "AHP_INSTANCE_MISMATCH");

        var lookup = args.Remove("receiptOnly");
        var fingerprint = SHA256.HashData(Encoding.UTF8.GetBytes(method + "\n" + args.ToJsonString()));
        Entry entry;
        lock (_entries)
        {
            while (_order.TryPeek(out var first) && Environment.TickCount64 - _entries[first].Created > 300_000
                && _entries[first].Result.IsValueCreated)
                _entries.Remove(_order.Dequeue());
            if (_entries.TryGetValue(key, out var existing))
            {
                if (!fingerprint.AsSpan().SequenceEqual(existing.Fingerprint))
                    return OkResult.Fail("Request key reused with different arguments.", "AHP_KEY_CONFLICT");
                entry = existing;
            }
            else
            {
                if (lookup) return OkResult.Fail("Outcome unknown. Check the snapshot.", "AHP_OUTCOME_UNKNOWN");
                if (_entries.Count >= 8192) return OkResult.Fail("Receipt capacity reached.", "AHP_RECEIPTS_FULL");
                entry = new Entry(fingerprint, Environment.TickCount64, new Lazy<object>(() =>
                {
                    try { return dispatch(); }
                    catch { return OkResult.Fail("Outcome unknown. Check the snapshot.", "AHP_OUTCOME_UNKNOWN"); }
                }));
                _entries.Add(key, entry);
                _order.Enqueue(key);
            }
        }
        return entry.Result.Value;
    }
}
