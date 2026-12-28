namespace Janus.Runtime;

// Attribute wall time once, even when parallel tools share a batch. A human
// prompt takes precedence over the enclosing tool until the last prompt ends.
internal sealed class TurnTimer(TimeProvider clock)
{
    private readonly long _start=clock.GetTimestamp();
    private readonly Lock _gate=new();
    private long _last=clock.GetTimestamp();
    internal Action<bool>? ApprovalBoundary { get; set; }
    private int _approvals, _tools, _models;
    private TimeSpan _approval, _tool, _model;

    internal long ElapsedMs => (long)clock.GetElapsedTime(_start).TotalMilliseconds;

    private long Advance()
    {
        var now=clock.GetTimestamp();
        var elapsed=clock.GetElapsedTime(_last,now);
        string? operation = null;
        if (_approvals>0) { _approval+=elapsed; operation = "Approval.Wait"; }
        else if (_tools>0) { _tool+=elapsed; operation = "Tool.Execute"; }
        else if (_models>0) { _model+=elapsed; operation = "Model.Request"; }
        if (operation != null)
            JanusTelemetry.Duration.Record(elapsed.TotalMilliseconds, new KeyValuePair<string, object?>("operation", operation));
        _last=now;
        return now;
    }

    private sealed class Period(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    private IDisposable Measure(Action<int> change)
    {
        lock (_gate) { Advance(); change(1); }
        return new Period(()=> { lock (_gate) { Advance(); change(-1); } });
    }

    internal IDisposable Approval() => Measure(n=>
    {
        _approvals+=n;
        if (_approvals==0 || n==1 && _approvals==1) ApprovalBoundary?.Invoke(n>0);
    });
    internal IDisposable Model() => Measure(n=>_models+=n);
    internal IDisposable ToolBatch() => Measure(n=>_tools+=n);

    internal TurnUsageEvent Snapshot(TurnUsageEvent usage)
    {
        lock (_gate)
        {
            var now=Advance();
            return usage with
            {
                ElapsedMs=(long)clock.GetElapsedTime(_start,now).TotalMilliseconds,
                ApprovalMs=(long)_approval.TotalMilliseconds,
                ModelMs=(long)_model.TotalMilliseconds,
                ToolMs=(long)_tool.TotalMilliseconds
            };
        }
    }
}
