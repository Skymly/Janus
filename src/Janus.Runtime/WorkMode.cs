namespace Janus.Runtime;

public sealed record WorkModeDescriptor(
    string Id,
    string Label,
    string Description,
    bool AllowWriteFile,
    bool AllowRunCommand,
    bool AllowUpdatePlan,
    bool AllowMcpTools,
    string Instructions);

public static class WorkModes
{
    public static WorkModeDescriptor Code { get; } = new(
        Id: "code",
        Label: "Code",
        Description: "Read, edit files, and run commands",
        AllowWriteFile: true,
        AllowRunCommand: true,
        AllowUpdatePlan: true,
        AllowMcpTools: true,
        Instructions: string.Empty);

    public static WorkModeDescriptor Ask { get; } = new(
        Id: "ask",
        Label: "Ask",
        Description: "Read-only exploration and Q&A",
        AllowWriteFile: false,
        AllowRunCommand: false,
        AllowUpdatePlan: false,
        AllowMcpTools: false,
        Instructions: "Coding work mode: Ask (read-only). Inspect the workspace and answer the user's question clearly. Do not modify files or run commands.");

    public static WorkModeDescriptor Plan { get; } = new(
        Id: "plan",
        Label: "Plan",
        Description: "Inspect workspace and draft an implementation plan",
        AllowWriteFile: false,
        AllowRunCommand: false,
        AllowUpdatePlan: true,
        AllowMcpTools: false,
        Instructions: "Coding work mode: Plan (read-only planning). Inspect the workspace, identify constraints or open questions, call UpdatePlan to publish structured steps, and present a clear implementation plan for user review. Do not modify files or run commands.");

    public static IReadOnlyList<WorkModeDescriptor> Coding { get; } = [Code, Plan, Ask];

    public static WorkModeDescriptor Default => Code;

    public static bool TryResolve(string? id, out WorkModeDescriptor? descriptor)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            descriptor = null;
            return false;
        }

        var trimmed = id.Trim();
        foreach (var candidate in Coding)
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

    public static WorkModeDescriptor Resolve(string? id) =>
        TryResolve(id, out var descriptor) && descriptor is not null ? descriptor : Default;
}
