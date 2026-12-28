using System.Diagnostics;
using System.Net.Http.Json;
using System.Threading.Channels;
using Janus.Runtime;

namespace Janus.Host;

/// <summary>Optional OTLP/HTTP JSON export. Only fixed operation names, timing
/// and trace relationships leave the process, never Activity tags or baggage.</summary>
public sealed class LocalTraceExport : IAsyncDisposable
{
    private readonly Channel<object> _queue = Channel.CreateBounded<object>(new BoundedChannelOptions(512)
        { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });
    private readonly CancellationTokenSource _stop = new();
    private readonly ActivityListener _listener;
    private readonly Task _pump;

    public static LocalTraceExport? Start(string? endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme == "http" &&
        uri.Host == "127.0.0.1" && uri.UserInfo == "" && uri.PathAndQuery == "/" && uri.Fragment == ""
            ? new LocalTraceExport(new Uri(uri, "/v1/traces")) : null;

    private LocalTraceExport(Uri endpoint)
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => ReferenceEquals(source, JanusTelemetry.Source),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = span =>
            {
                var start = (span.StartTimeUtc.Ticks - DateTime.UnixEpoch.Ticks) * 100L;
                _queue.Writer.TryWrite(new
                {
                    traceId = span.TraceId.ToHexString(), spanId = span.SpanId.ToHexString(),
                    parentSpanId = span.ParentSpanId == default ? "" : span.ParentSpanId.ToHexString(),
                    name = span.OperationName, kind = 1, startTimeUnixNano = start.ToString(),
                    endTimeUnixNano = (start + span.Duration.Ticks * 100L).ToString()
                });
            }
        };
        ActivitySource.AddActivityListener(_listener);
        _pump = Task.Run(() => ExportAsync(endpoint, _stop.Token));
    }

    private async Task ExportAsync(Uri endpoint, CancellationToken token)
    {
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false,
            ActivityHeadersPropagator = null }) { Timeout = TimeSpan.FromSeconds(2) };
        while (await _queue.Reader.WaitToReadAsync(token).ConfigureAwait(false))
        {
            await Task.Delay(100, token).ConfigureAwait(false);
            var spans = new List<object>();
            while (spans.Count < 128 && _queue.Reader.TryRead(out var span)) spans.Add(span);
            var resource = new { attributes = new[] { new { key = "service.name", value = new { stringValue = "janus" } } } };
            var scopeSpans = new[] { new { scope = new { name = "Janus" }, spans } };
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
                    { Content = JsonContent.Create(new { resourceSpans = new[] { new { resource, scopeSpans } } }) };
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _listener.Dispose();
        _queue.Writer.TryComplete();
        _stop.Cancel();
        try { await _pump.ConfigureAwait(false); } catch (OperationCanceledException) { }
        _stop.Dispose();
    }
}
