namespace Janus.Runtime;

public abstract record HistoryItem(string TurnId)
{
    public static UserMessageHistory User(string turnId, string text) => new(turnId, text);

    public static AgentMessageHistory Agent(string turnId, string text) => new(turnId, text);

    public static ReasoningHistory Reasoning(string turnId, string text) => new(turnId, text);

    public static CommandExecutionHistory Command(string turnId, string text) => new(turnId, text);

    public static FileChangeHistory FileChange(string turnId, string text) => new(turnId, text);

    public static ToolCallHistory ToolCall(string turnId, string text) => new(turnId, text);

    public static PlanHistory Plan(string turnId, string text) => new(turnId, text);

    public static CompactionHistory Compaction(string turnId, string summary, string compactedThroughTurnId) =>
        new(turnId, summary, compactedThroughTurnId);
}

public sealed record UserMessageHistory(string TurnId, string Text) : HistoryItem(TurnId);

public sealed record AgentMessageHistory(string TurnId, string Text) : HistoryItem(TurnId);

public sealed record ReasoningHistory(string TurnId, string Text) : HistoryItem(TurnId);

public sealed record CommandExecutionHistory(string TurnId, string Text) : HistoryItem(TurnId);

public sealed record FileChangeHistory(string TurnId, string Text) : HistoryItem(TurnId);

public sealed record ToolCallHistory(string TurnId, string Text) : HistoryItem(TurnId);

public sealed record PlanHistory(string TurnId, string Text) : HistoryItem(TurnId);

public sealed record CompactionHistory(string TurnId, string Summary, string CompactedThroughTurnId) : HistoryItem(TurnId);