namespace Janus.Runtime;

public interface IMode
{
    string Name { get; }
    string Instructions { get; }
}

public sealed class CodingLiteMode : IMode
{
    public string Name => "coding";

    public string Instructions =>
        "You are a coding agent working in a single workspace folder. " +
        "Read files, edit files, and run shell commands to complete the user's task. " +
        "Prefer small, reviewable changes. Do not work outside the workspace.";
}
