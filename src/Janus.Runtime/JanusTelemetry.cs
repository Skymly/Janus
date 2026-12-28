using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Janus.Runtime;

internal static class JanusTelemetry
{
    internal static readonly ActivitySource Source = new("Janus");
    private static readonly Meter Meter = new("Janus");
    internal static readonly Counter<long> Rejections = Meter.CreateCounter<long>("janus.gateway.rejections");
    private static readonly Counter<long> Operations = Meter.CreateCounter<long>("janus.operations");
    internal static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("janus.duration", "ms");

    internal static Activity? Start(string operation)
    {
        Operations.Add(1, new KeyValuePair<string, object?>("operation", operation));
        return Source.StartActivity(operation);
    }
}
