namespace Janus.Host;

public sealed record GatewayError(string Code, string Category, string Severity, string Source,
    DateTimeOffset ObservedAt, string Summary, string? WikiId, bool Retryable, bool RequiresUserAction);

public static class GatewayErrors
{
    // Only catalog text crosses into diagnostics. Never copy legacy error details,
    // unrecognized error codes, arguments, paths or exception messages.
    public static GatewayError Describe(string code)
    {
        var (category, summary, wiki, retry) = code switch
        {
            "AHP_TOKEN_REJECTED" => ("authentication", "AHP token rejected.", "gateway.authentication", false),
            "AHP_ACTION_QUEUE_OVERFLOW" => ("transport", "Subscription requires a fresh snapshot.", "gateway.reconnect", true),
            "AHP_INSTANCE_MISMATCH" => ("transport", "Gateway identity changed.", "gateway.reconnect", false),
            "AHP_OUTCOME_UNKNOWN" => ("execution", "Outcome unknown. Inspect the snapshot before continuing.", "gateway.reconnect", false),
            "AHP_KEY_CONFLICT" => ("protocol", "Request identity conflict.", null, false),
            "AHP_RECEIPTS_FULL" => ("capacity", "Request receipt capacity reached.", null, true),
            "AHP_DISPATCH_FAILED" => ("execution", "Gateway dispatch failed.", null, false),
            "HTTP_429" => ("provider", "Provider rate limited a request.", "troubleshooting.rate-limit", true),
            "TURN_FAILED" => ("execution", "A Turn did not complete.", "gateway.workers", false),
            "request_too_large" => ("protocol", "Request exceeds the size limit.", null, false),
            "method_not_found" => ("protocol", "Method not found.", null, false),
            _ => ("request", "Request rejected.", null, false)
        };
        return new(category == "request" ? "request_rejected" : code, category, retry ? "warning" : "error",
            "gateway", DateTimeOffset.UtcNow, summary, wiki, retry, !retry);
    }
}
