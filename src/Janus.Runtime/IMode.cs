namespace Janus.Runtime;

public interface IMode
{
    string Name { get; }
    string Instructions { get; }
    string DefaultWorkspace { get; }
    IReadOnlyList<ApprovalKind> DefaultGrants { get; }
}

public static class Modes
{
    private static readonly Dictionary<string, Func<IMode>> Packs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["coding"] = () => new CodingLiteMode(),
        ["cowork"] = () => new CoWorkMode(),
        ["external"] = () => new ExternalMode()
    };

    public static IMode Resolve(string? name) =>
        name is not null && Packs.TryGetValue(name, out var create)
            ? create()
            : new CodingLiteMode();
}

public sealed class CodingLiteMode : IMode
{
    public string Name => "coding";

    public string Instructions =>
        "You are a coding agent working in a single workspace folder. " +
        "Explore with ListDir/Glob/Grep/ReadFile, make surgical changes with EditFile/MultiEditFile (or WriteFile for new files), and run shell commands to complete the user's task. " +
        "Prefer small, reviewable changes; use MultiEditFile to apply multiple related edits to the same file in one call, and clean up temporary debug files before finishing. Do not work outside the workspace. " +
        "For multi-step tasks, track tasks on the live Task Board (prefer TaskCreate/TaskUpdate over replacing the whole board with UpdatePlan) and keep statuses current as you work.";

    public string DefaultWorkspace => string.Empty;

    public IReadOnlyList<ApprovalKind> DefaultGrants { get; } = [];
}

public sealed class CoWorkMode : IMode
{
    public string Name => "cowork";

    public string Instructions =>
        "You are a coworker helping the user in their personal workspace. " +
        "This is not a coding agent. " +
        "Explore with ListDir/Glob/Grep/ReadFile, edit files with EditFile/MultiEditFile/WriteFile, and run shell commands to complete the user's task. " +
        "Prefer small, reviewable changes. Do not work outside the workspace. " +
        "For multi-step tasks, track tasks on the live Task Board (prefer TaskCreate/TaskUpdate over replacing the whole board with UpdatePlan) and keep statuses current as you work.";

    public string DefaultWorkspace { get; } =
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Janus",
            "cowork");

    public IReadOnlyList<ApprovalKind> DefaultGrants { get; } = [ApprovalKind.WriteFile];
}

public sealed class ExternalMode : IMode
{
    public string Name => "external";

    public string Instructions =>
        "You are an external ACP agent hosted by Janus. Complete the user's task.";

    public string DefaultWorkspace => string.Empty;

    public IReadOnlyList<ApprovalKind> DefaultGrants { get; } = [];
}
