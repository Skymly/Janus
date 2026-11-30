namespace Janus.Runtime;

public enum ApprovalPolicyKind
{
    Default,
    Auto,
    Assist,
    Bypass
}

public sealed record ApprovalPolicyDescriptor(
    ApprovalPolicyKind Kind,
    string Id,
    string Label,
    string Description);

public static class ApprovalPolicies
{
    public static ApprovalPolicyDescriptor Default { get; } = new(
        Kind: ApprovalPolicyKind.Default,
        Id: "default",
        Label: "默认审批",
        Description: "Prompt before writing files, running commands, or calling MCP tools");

    public static ApprovalPolicyDescriptor Auto { get; } = new(
        Kind: ApprovalPolicyKind.Auto,
        Id: "auto",
        Label: "自动审批",
        Description: "Rule-based auto-approval for safe workspace writes and read/build commands; escalates risky actions");

    public static ApprovalPolicyDescriptor Assist { get; } = new(
        Kind: ApprovalPolicyKind.Assist,
        Id: "assist",
        Label: "辅助审批",
        Description: "Auxiliary model evaluates action risk; escalates uncertain or high-risk actions");

    public static ApprovalPolicyDescriptor Bypass { get; } = new(
        Kind: ApprovalPolicyKind.Bypass,
        Id: "bypass",
        Label: "完全访问",
        Description: "Auto-approve all tool calls within workspace bounds");

    public static IReadOnlyList<ApprovalPolicyDescriptor> All { get; } = [Default, Auto, Assist, Bypass];

    public static bool TryResolve(string? id, out ApprovalPolicyDescriptor? descriptor)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            descriptor = null;
            return false;
        }

        var trimmed = id.Trim();
        foreach (var candidate in All)
        {
            if (string.Equals(candidate.Id, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                descriptor = candidate;
                return true;
            }
        }

        descriptor = null;
        return false;
    }

    public static ApprovalPolicyDescriptor Resolve(string? id) =>
        TryResolve(id, out var descriptor) && descriptor is not null ? descriptor : Default;
}
