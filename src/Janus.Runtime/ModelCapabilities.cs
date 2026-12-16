namespace Janus.Runtime;

public enum ThinkingWireKind
{
    None,
    ReasoningEffort,
    DeepSeekThinking,
    MiniMaxThinking
}

public enum FastWireKind
{
    None,
    ServiceTierPriority,
    ModelVariantSwap
}

public sealed record ContextWindowOption(int Tokens, string Label, string? Hint = null);

public sealed record ModelCapabilities(
    string[] ThinkingLevels,
    string? DefaultThinkingLevel,
    ThinkingWireKind ThinkingWire,
    bool RequiresReasoningReplay,
    int DefaultContextWindowTokens,
    int MaxOutputTokens,
    ContextWindowOption[] ContextWindows,
    bool FastSupported,
    FastWireKind FastWire,
    string? FastModelId,
    string? FastHint)
{
    public bool SupportsThinkingReplay => ThinkingWire == ThinkingWireKind.DeepSeekThinking && ThinkingLevels.Length > 0;
    public bool ImageInput { get; init; }
}

public sealed record ModelCapabilityOverrides(
    string[]? ThinkingLevels = null,
    string? DefaultThinkingLevel = null,
    ThinkingWireKind? ThinkingWire = null,
    bool? RequiresReasoningReplay = null,
    int? DefaultContextWindowTokens = null,
    int? MaxOutputTokens = null,
    ContextWindowOption[]? ContextWindows = null,
    bool? FastSupported = null,
    FastWireKind? FastWire = null,
    string? FastModelId = null,
    string? FastHint = null,
    bool? ImageInput = null);

public sealed record ModelDescriptor(
    string Id,
    string DisplayName,
    string ProviderId,
    ModelCapabilities Capabilities)
{
    public bool IsDefault { get; init; }
}

public sealed record ModelOptions(
    string? ThinkingLevel = null,
    int? ContextWindowTokens = null,
    bool? FastMode = null);

public sealed record EffectiveModelOptions(
    string? ThinkingLevel,
    int ContextWindowTokens,
    int MaxOutputTokens,
    bool FastMode,
    string? FastModelId,
    ThinkingWireKind ThinkingWire,
    FastWireKind FastWire);

public static class ModelCapabilityRegistry
{
    private static readonly Dictionary<string, int> CanonicalThinkingRanks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["off"] = 0,
        ["none"] = 0,
        ["minimal"] = 1,
        ["low"] = 2,
        ["medium"] = 3,
        ["high"] = 4,
        ["xhigh"] = 5,
        ["max"] = 6
    };

    public static bool IsCanonicalThinkingLevel(string? level) =>
        !string.IsNullOrWhiteSpace(level) && CanonicalThinkingRanks.ContainsKey(level.Trim());

    public static string FormatTokens(int tokens)
    {
        if (tokens is 1_000_000 or 1_047_576 or 1_048_576 or 1_050_000)
        {
            return "1M";
        }

        if (tokens == 262_144)
        {
            return "256K";
        }

        if (tokens == 131_072)
        {
            return "128K";
        }

        if (tokens >= 1_000_000 && tokens % 1_000_000 == 0)
        {
            return (tokens / 1_000_000) + "M";
        }

        if (tokens >= 1_000)
        {
            return (tokens / 1_000) + "K";
        }

        return tokens.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public static ModelCapabilities Resolve(string? providerId, string modelId, ModelCapabilityOverrides? overrides = null)
        => Resolve(providerId, modelId, overrides, baseUrl: null);

    public static ModelCapabilities Resolve(string? providerId, string modelId, ModelCapabilityOverrides? overrides, string? baseUrl)
    {
        var bare = BareModelId(modelId);
        var isDirectMiniMaxEndpoint = IsDirectMiniMaxEndpoint(baseUrl);
        var baseline = MatchPreset(bare, IsDirectMiniMaxM3(modelId, baseUrl), isDirectMiniMaxEndpoint);
        if (baseline.ThinkingWire == ThinkingWireKind.DeepSeekThinking
            && IsReplayRoute(providerId, modelId, baseUrl))
        {
            baseline = baseline with { ThinkingLevels = ["none", "low", "high", "max"], DefaultThinkingLevel = "none" };
        }
        return ApplyOverrides(baseline, overrides) with { ImageInput = overrides?.ImageInput == true };
    }

    internal static bool IsReplayRoute(string? providerId, string model, string? baseUrl)
    {
        if (model.ToLowerInvariant() is not ("deepseek-flash" or "deepseek-v4.1-flash" or "deepseek-v4-flash" or "deepseek-v4-pro"))
            return false;
        if (baseUrl is null)
            return providerId is "deepseek" or "opencode-go";
        return Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort
            && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            && (uri.IdnHost, uri.AbsolutePath.TrimEnd('/')) is
                ("api.deepseek.com", "" or "/v1") or ("opencode.ai", "/inference/go/openai/v1");
    }

    internal static bool IsDirectMiniMaxM3(string modelId, string? baseUrl) =>
        string.Equals(modelId, ChatClientFactory.MiniMaxModel, StringComparison.OrdinalIgnoreCase)
        && IsDirectMiniMaxEndpoint(baseUrl);

    internal static bool IsDirectMiniMaxEndpoint(string? baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var endpoint)
        && endpoint.Scheme == Uri.UriSchemeHttps
        && endpoint.IsDefaultPort
        && endpoint.IdnHost is "api.minimax.cn" or "api.minimax.io" or "api.minimaxi.com"
        && endpoint.AbsolutePath.TrimEnd('/') == "/v1"
        && string.IsNullOrEmpty(endpoint.UserInfo)
        && string.IsNullOrEmpty(endpoint.Query)
        && string.IsNullOrEmpty(endpoint.Fragment);

    public static EffectiveModelOptions ResolveEffective(ModelOptions? requested, ModelCapabilities caps)
    {
        var thinking = ResolveThinking(requested?.ThinkingLevel, caps);
        var contextWindow = ResolveContextWindow(requested?.ContextWindowTokens, caps);
        var fastMode = caps.FastSupported && (requested?.FastMode ?? false);
        var fastModelId = fastMode && caps.FastWire == FastWireKind.ModelVariantSwap && !string.IsNullOrWhiteSpace(caps.FastModelId)
            ? caps.FastModelId
            : null;
        return new EffectiveModelOptions(
            thinking,
            contextWindow,
            caps.MaxOutputTokens,
            fastMode,
            fastModelId,
            caps.ThinkingWire,
            caps.FastWire);
    }

    private static ModelCapabilities MatchPreset(string bareModelId, bool isDirectMiniMaxM3, bool isDirectMiniMaxEndpoint)
    {
        if (isDirectMiniMaxM3)
        {
            return new ModelCapabilities(
                ThinkingLevels: ["none", "high"],
                DefaultThinkingLevel: "high",
                ThinkingWire: ThinkingWireKind.MiniMaxThinking,
                RequiresReasoningReplay: false,
                DefaultContextWindowTokens: 1_000_000,
                MaxOutputTokens: 0,
                ContextWindows: [new ContextWindowOption(1_000_000, "1M")],
                FastSupported: false,
                FastWire: FastWireKind.None,
                FastModelId: null,
                FastHint: null);
        }

        if (bareModelId.StartsWith("gpt-5.4-mini", StringComparison.OrdinalIgnoreCase))
        {
            return new ModelCapabilities(
                ThinkingLevels: ["none", "low", "medium", "high"],
                DefaultThinkingLevel: "none",
                ThinkingWire: ThinkingWireKind.ReasoningEffort,
                RequiresReasoningReplay: false,
                DefaultContextWindowTokens: 400_000,
                MaxOutputTokens: 128_000,
                ContextWindows: [new ContextWindowOption(400_000, "400K")],
                FastSupported: true,
                FastWire: FastWireKind.ServiceTierPriority,
                FastModelId: null,
                FastHint: "Priority");
        }

        if (bareModelId.StartsWith("gpt-5.6", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("gpt-6", StringComparison.OrdinalIgnoreCase))
        {
            return new ModelCapabilities(
                ThinkingLevels: ["none", "low", "medium", "high", "xhigh", "max"],
                DefaultThinkingLevel: "medium",
                ThinkingWire: ThinkingWireKind.ReasoningEffort,
                RequiresReasoningReplay: false,
                DefaultContextWindowTokens: 1_050_000,
                MaxOutputTokens: 128_000,
                ContextWindows: [new ContextWindowOption(1_050_000, "1M")],
                FastSupported: true,
                FastWire: FastWireKind.ServiceTierPriority,
                FastModelId: null,
                FastHint: "Priority");
        }

        if (bareModelId.StartsWith("gpt-5", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("o3", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("o4", StringComparison.OrdinalIgnoreCase))
        {
            return new ModelCapabilities(
                ThinkingLevels: ["low", "medium", "high", "xhigh"],
                DefaultThinkingLevel: "medium",
                ThinkingWire: ThinkingWireKind.ReasoningEffort,
                RequiresReasoningReplay: false,
                DefaultContextWindowTokens: 400_000,
                MaxOutputTokens: 32_768,
                ContextWindows: [new ContextWindowOption(400_000, "400K")],
                FastSupported: true,
                FastWire: FastWireKind.ServiceTierPriority,
                FastModelId: null,
                FastHint: "Priority");
        }

        if (bareModelId.StartsWith("grok-4.7", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("grok-4", StringComparison.OrdinalIgnoreCase))
        {
            return new ModelCapabilities(
                ThinkingLevels: ["low", "medium", "high", "xhigh"],
                DefaultThinkingLevel: "high",
                ThinkingWire: ThinkingWireKind.ReasoningEffort,
                RequiresReasoningReplay: false,
                DefaultContextWindowTokens: 200_000,
                MaxOutputTokens: 32_768,
                ContextWindows:
                [
                    new ContextWindowOption(200_000, "200K", "标准"),
                    new ContextWindowOption(500_000, "500K", "2x 长上下文")
                ],
                FastSupported: true,
                FastWire: FastWireKind.ServiceTierPriority,
                FastModelId: null,
                FastHint: "2x");
        }

        if (bareModelId.StartsWith("claude-", StringComparison.OrdinalIgnoreCase))
        {
            var fast = bareModelId.Contains("opus", StringComparison.OrdinalIgnoreCase)
                || bareModelId.Contains("sonnet", StringComparison.OrdinalIgnoreCase);
            return new ModelCapabilities(
                ThinkingLevels: ["off", "low", "medium", "high", "max"],
                DefaultThinkingLevel: "medium",
                ThinkingWire: ThinkingWireKind.ReasoningEffort,
                RequiresReasoningReplay: false,
                DefaultContextWindowTokens: 200_000,
                MaxOutputTokens: 32_768,
                ContextWindows:
                [
                    new ContextWindowOption(200_000, "200K", "标准"),
                    new ContextWindowOption(1_000_000, "1M", "长上下文")
                ],
                FastSupported: fast,
                FastWire: fast ? FastWireKind.ServiceTierPriority : FastWireKind.None,
                FastModelId: null,
                FastHint: fast ? "Fast" : null);
        }

        if (bareModelId.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase))
        {
            return new ModelCapabilities(
                ThinkingLevels: ["off", "low", "medium", "high"],
                DefaultThinkingLevel: "medium",
                ThinkingWire: ThinkingWireKind.ReasoningEffort,
                RequiresReasoningReplay: false,
                DefaultContextWindowTokens: 1_000_000,
                MaxOutputTokens: 65_536,
                ContextWindows: [new ContextWindowOption(1_000_000, "1M")],
                FastSupported: false,
                FastWire: FastWireKind.None,
                FastModelId: null,
                FastHint: null);
        }

        if (bareModelId.StartsWith("deepseek-v4", StringComparison.OrdinalIgnoreCase)
            || bareModelId.Equals("deepseek-flash", StringComparison.OrdinalIgnoreCase))
        {
            return new ModelCapabilities(
                ThinkingLevels: [],
                DefaultThinkingLevel: null,
                ThinkingWire: ThinkingWireKind.DeepSeekThinking,
                RequiresReasoningReplay: true,
                DefaultContextWindowTokens: 1_000_000,
                MaxOutputTokens: 384_000,
                ContextWindows: [new ContextWindowOption(1_000_000, "1M")],
                FastSupported: false,
                FastWire: FastWireKind.None,
                FastModelId: null,
                FastHint: null);
        }

        if (bareModelId.StartsWith("deepseek-", StringComparison.OrdinalIgnoreCase))
        {
            return new ModelCapabilities(
                ThinkingLevels: [],
                DefaultThinkingLevel: null,
                ThinkingWire: ThinkingWireKind.DeepSeekThinking,
                RequiresReasoningReplay: true,
                DefaultContextWindowTokens: 128_000,
                MaxOutputTokens: 8_192,
                ContextWindows: [new ContextWindowOption(128_000, "128K")],
                FastSupported: false,
                FastWire: FastWireKind.None,
                FastModelId: null,
                FastHint: null);
        }

        if (bareModelId.Equals("hy3", StringComparison.OrdinalIgnoreCase))
        {
            return new ModelCapabilities(
                ThinkingLevels: ["none", "low", "high"],
                DefaultThinkingLevel: "none",
                ThinkingWire: ThinkingWireKind.ReasoningEffort,
                RequiresReasoningReplay: false,
                DefaultContextWindowTokens: 256_000,
                MaxOutputTokens: 128_000,
                ContextWindows: [new ContextWindowOption(256_000, "256K")],
                FastSupported: false,
                FastWire: FastWireKind.None,
                FastModelId: null,
                FastHint: null);
        }

        if (bareModelId.StartsWith("hy4", StringComparison.OrdinalIgnoreCase))
        {
            return new ModelCapabilities(
                ThinkingLevels: ["none", "high"],
                DefaultThinkingLevel: "none",
                ThinkingWire: ThinkingWireKind.ReasoningEffort,
                RequiresReasoningReplay: false,
                DefaultContextWindowTokens: 1_048_576,
                MaxOutputTokens: 65_536,
                ContextWindows: [new ContextWindowOption(1_048_576, "1M")],
                FastSupported: false,
                FastWire: FastWireKind.None,
                FastModelId: null,
                FastHint: null);
        }

        if (bareModelId.StartsWith("gpt-4.1", StringComparison.OrdinalIgnoreCase))
        {
            return new ModelCapabilities(
                ThinkingLevels: [],
                DefaultThinkingLevel: null,
                ThinkingWire: ThinkingWireKind.None,
                RequiresReasoningReplay: false,
                DefaultContextWindowTokens: 1_047_576,
                MaxOutputTokens: 32_768,
                ContextWindows: [new ContextWindowOption(1_047_576, "1M")],
                FastSupported: false,
                FastWire: FastWireKind.None,
                FastModelId: null,
                FastHint: null);
        }

        if (!isDirectMiniMaxEndpoint && bareModelId.StartsWith("minimax-m3.1-flash", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(1_000_000, 131_072, ["low", "medium", "high", "xhigh", "max"], ThinkingWireKind.ReasoningEffort);
        }

        if (bareModelId.StartsWith("glm-5", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(1_000_000, 128_000, ["low", "medium", "high"], ThinkingWireKind.ReasoningEffort);
        }

        if (bareModelId.StartsWith("glm-4.7", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("glm-4.6", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("glm-4.5", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(200_000, 65_536);
        }

        if (bareModelId.StartsWith("kimi-k3", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(1_048_576, 131_072, ["low", "medium", "high", "max"], ThinkingWireKind.ReasoningEffort);
        }

        if (bareModelId.StartsWith("kimi-k2", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(262_144, 65_536);
        }

        if (bareModelId.StartsWith("qwen4", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("qwen3.8", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("qwen3.7", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("qwen3-coder", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("qwen3.5", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(1_000_000, 131_072);
        }

        if (bareModelId.StartsWith("mimo-v2", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(1_048_576, 131_072);
        }

        if (bareModelId.StartsWith("step-5", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("longcat-2", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(1_000_000, 65_536);
        }

        if (bareModelId.StartsWith("doubao-seed-2", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("doubao-seed-code", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(256_000, 65_536);
        }

        if (bareModelId.StartsWith("gpt-4o", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(128_000, 16_384);
        }

        if (bareModelId.StartsWith("gpt-oss-", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(131_072, 32_768, ["low", "medium", "high"], ThinkingWireKind.ReasoningEffort);
        }

        if (bareModelId.StartsWith("codestral", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("devstral", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(256_000, 32_768);
        }

        if (bareModelId.StartsWith("magistral", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(128_000, 32_768, ["low", "medium", "high"], ThinkingWireKind.ReasoningEffort);
        }

        if (bareModelId.StartsWith("mistral-", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("ministral", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(128_000, 32_768);
        }

        if (bareModelId.StartsWith("command-a", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(256_000, 8_192);
        }

        if (bareModelId.StartsWith("command-r", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(128_000, 4_096);
        }

        if (bareModelId.StartsWith("sonar-reasoning", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("sonar-deep-research", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(128_000, 16_384, ["low", "medium", "high"], ThinkingWireKind.ReasoningEffort);
        }

        if (bareModelId.StartsWith("sonar-pro", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(200_000, 8_192);
        }

        if (bareModelId.Equals("sonar", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(128_000, 8_192);
        }

        if (bareModelId.StartsWith("llama-4", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(1_000_000, 32_768);
        }

        if (bareModelId.StartsWith("llama-3.3", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("llama-3.1", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(131_072, 32_768);
        }

        if (bareModelId.StartsWith("qwen3-", StringComparison.OrdinalIgnoreCase)
            || bareModelId.StartsWith("qwq-", StringComparison.OrdinalIgnoreCase))
        {
            return StaticCapabilities(131_072, 32_768);
        }

        return new ModelCapabilities(
            ThinkingLevels: [],
            DefaultThinkingLevel: null,
            ThinkingWire: ThinkingWireKind.None,
            RequiresReasoningReplay: false,
            DefaultContextWindowTokens: 0,
            MaxOutputTokens: 0,
            ContextWindows: [],
            FastSupported: false,
            FastWire: FastWireKind.None,
            FastModelId: null,
            FastHint: null);
    }

    private static ModelCapabilities StaticCapabilities(
        int contextTokens,
        int maxOutputTokens,
        string[]? thinkingLevels = null,
        ThinkingWireKind thinkingWire = ThinkingWireKind.None) =>
        new(
            ThinkingLevels: thinkingLevels ?? [],
            DefaultThinkingLevel: null,
            ThinkingWire: thinkingWire,
            RequiresReasoningReplay: false,
            DefaultContextWindowTokens: contextTokens,
            MaxOutputTokens: maxOutputTokens,
            ContextWindows: [new ContextWindowOption(contextTokens, FormatTokens(contextTokens))],
            FastSupported: false,
            FastWire: FastWireKind.None,
            FastModelId: null,
            FastHint: null);

    private static ModelCapabilities ApplyOverrides(ModelCapabilities baseline, ModelCapabilityOverrides? overrides)
    {
        if (overrides is null)
        {
            return baseline;
        }

        var isNativeMiniMax = baseline.ThinkingWire == ThinkingWireKind.MiniMaxThinking;
        var useBaselineThinking = baseline.ThinkingWire == ThinkingWireKind.DeepSeekThinking
            || isNativeMiniMax || overrides.ThinkingWire == ThinkingWireKind.MiniMaxThinking;
        var thinkingLevels = !useBaselineThinking && overrides.ThinkingLevels is { Length: > 0 } customLevels
            ? customLevels.Where(IsCanonicalThinkingLevel).Select(l => l.Trim().ToLowerInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : baseline.ThinkingLevels;
        var thinkingWire = useBaselineThinking
            ? baseline.ThinkingWire
            : overrides.ThinkingWire ?? (thinkingLevels.Length > 0 && baseline.ThinkingWire == ThinkingWireKind.None
                ? ThinkingWireKind.ReasoningEffort
                : baseline.ThinkingWire);
        var configuredDefault = overrides.DefaultThinkingLevel?.Trim();
        if (isNativeMiniMax && string.Equals(configuredDefault, "off", StringComparison.OrdinalIgnoreCase))
        {
            configuredDefault = "none";
        }

        var defaultThinking = thinkingLevels.FirstOrDefault(level =>
                string.Equals(level, configuredDefault, StringComparison.OrdinalIgnoreCase))
            ?? thinkingLevels.FirstOrDefault(level =>
                string.Equals(level, baseline.DefaultThinkingLevel, StringComparison.OrdinalIgnoreCase));
        var requiresReplay = useBaselineThinking
            ? baseline.RequiresReasoningReplay
            : overrides.RequiresReasoningReplay ?? baseline.RequiresReasoningReplay;

        var contextWindows = overrides.ContextWindows is { Length: > 0 } customWindows
            ? customWindows
            : baseline.ContextWindows;
        var defaultContext = overrides.DefaultContextWindowTokens is int customDefault && customDefault > 0
            ? customDefault
            : (contextWindows.Any(o => o.Tokens == baseline.DefaultContextWindowTokens)
                ? baseline.DefaultContextWindowTokens
                : (contextWindows.Length > 0 ? contextWindows[0].Tokens : 0));
        var maxOutput = overrides.MaxOutputTokens is int customOut && customOut > 0
            ? customOut
            : baseline.MaxOutputTokens;

        var fastModelId = overrides.FastModelId ?? baseline.FastModelId;
        var fastWire = overrides.FastWire
            ?? (!string.IsNullOrWhiteSpace(fastModelId)
                ? FastWireKind.ModelVariantSwap
                : baseline.FastWire);
        var fastSupported = overrides.FastSupported
            ?? (!string.IsNullOrWhiteSpace(fastModelId) || fastWire != FastWireKind.None || baseline.FastSupported);
        if (fastSupported && fastWire == FastWireKind.None)
        {
            fastWire = FastWireKind.ServiceTierPriority;
        }
        else if (!fastSupported)
        {
            fastWire = FastWireKind.None;
        }

        var fastHint = overrides.FastHint ?? baseline.FastHint;

        return new ModelCapabilities(
            thinkingLevels,
            defaultThinking,
            thinkingWire,
            requiresReplay,
            defaultContext,
            maxOutput,
            contextWindows,
            fastSupported,
            fastWire,
            fastModelId,
            fastHint);
    }

    private static string? ResolveThinking(string? requested, ModelCapabilities caps)
    {
        if ((caps.RequiresReasoningReplay && !caps.SupportsThinkingReplay) || caps.ThinkingLevels.Length == 0)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(requested))
        {
            return caps.DefaultThinkingLevel;
        }

        var trimmed = requested.Trim();
        foreach (var level in caps.ThinkingLevels)
        {
            if (string.Equals(level, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return level;
            }
        }

        if (!CanonicalThinkingRanks.TryGetValue(trimmed, out var targetRank))
        {
            return caps.DefaultThinkingLevel ?? caps.ThinkingLevels[0];
        }

        string? bestLower = null;
        var bestLowerRank = int.MinValue;
        string? lowestSupported = null;
        var lowestRank = int.MaxValue;

        foreach (var candidate in caps.ThinkingLevels)
        {
            if (!CanonicalThinkingRanks.TryGetValue(candidate, out var rank))
            {
                continue;
            }

            if (rank < lowestRank)
            {
                lowestRank = rank;
                lowestSupported = candidate;
            }

            if (rank <= targetRank && rank > bestLowerRank)
            {
                bestLowerRank = rank;
                bestLower = candidate;
            }
        }

        return bestLower ?? lowestSupported ?? caps.DefaultThinkingLevel ?? caps.ThinkingLevels[0];
    }

    private static int ResolveContextWindow(int? requested, ModelCapabilities caps)
    {
        if (requested is int tokens && caps.ContextWindows.Any(option => option.Tokens == tokens))
        {
            return tokens;
        }

        return caps.DefaultContextWindowTokens;
    }

    private static string BareModelId(string modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return string.Empty;
        }

        var slash = modelId.LastIndexOf('/');
        return slash >= 0 && slash + 1 < modelId.Length ? modelId[(slash + 1)..].Trim() : modelId.Trim();
    }
}
