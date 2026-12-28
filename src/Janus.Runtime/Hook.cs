using System.Collections.Immutable;
using System.Diagnostics;

namespace Janus.Runtime;

public enum HookStage { BeforeTurnStart, PreToolUse, PostToolUse, BeforeCompact, AfterTurnComplete }
public enum HookOverride { Inherit, Disable, Enable }
public enum HookAvailability { Ready, Overridden, UnsupportedRuntime, ReadOnlyWorkMode, ModeExcluded, Disabled, TrustRequired, WorkspaceMissing, CommandMissing, CredentialMissing }

public sealed record HookInfo(string DefinitionId, string ConfigHash, string Name, KnowledgeScope Scope, string Location,
    HookStage Stage, string? Tool, bool Enabled)
{
    public bool Trusted { get; init; }
    public bool CanRevokeTrust { get; init; }
    public HookOverride Override { get; init; }
    public HookAvailability Availability { get; init; }
}

public sealed record HookDiscovery(ImmutableArray<HookInfo> Definitions, ImmutableArray<KnowledgeDiagnostic> Diagnostics)
{
    public static HookDiscovery Empty { get; } = new([], []);
}

internal sealed record TurnHook(string DefinitionId, string Name, HookStage Stage, string? Tool, int? TimeoutMs, int? OutputChars,
    Func<bool> IsTrusted, Func<CancellationToken, Process?> Start, Func<string, bool> ContainsSecret, bool HighRisk = false)
{
    internal Func<byte[], int, int, CancellationToken, Task<HookResult>>? InvokeRemote { get; init; }
}

public enum HookOutcome { Running, Completed, Blocked, Failed, TimedOut, OutputLimitExceeded, Declined, Revoked, Cancelled }

public sealed record HookRunEvent(string SessionId, string TurnId, string ItemId, string DefinitionId, string Name, HookStage Stage,
    string? Tool, HookOutcome Outcome, int? ExitCode = null) : RuntimeEvent(SessionId, TurnId)
{
    public const string ItemPrefix = "hook:";
    public const string ItemServer = "hooks";
}
