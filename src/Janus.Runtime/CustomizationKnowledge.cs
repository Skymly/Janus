using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Janus.Runtime;

public enum KnowledgeScope { Global, Workspace }
public sealed record SkillInfo(string Id, string Name, string Description, KnowledgeScope Scope, string Location, string Version, bool Applicable);
public sealed record MemoryInfo(string Id, string Title, KnowledgeScope Scope, string Location, string Version);
public sealed record PathRuleInfo(string Id, KnowledgeScope Scope, string Location, string Version, ImmutableArray<string> Paths, bool Applicable);
public sealed record KnowledgeDiagnostic(KnowledgeScope Scope, string Location, string Message);
public sealed record KnowledgeDiscovery(ImmutableArray<SkillInfo> Skills, ImmutableArray<MemoryInfo> Memories,
    ImmutableArray<PathRuleInfo> PathRules, ImmutableArray<KnowledgeDiagnostic> Diagnostics)
{
    public static KnowledgeDiscovery Empty { get; } = new([], [], [], []);
    public bool RuntimeSupported { get; init; }
    public bool IndexTruncated { get; init; }
    public HookDiscovery Hooks { get; init; } = HookDiscovery.Empty;
}

public sealed record KnowledgeDocument(string Id, KnowledgeScope Scope, string Version, string Text);
public sealed record MemoryMatch(string Id, string Title, KnowledgeScope Scope, string Version, string Excerpt);
public sealed record MemoryWriteResult(string Id, KnowledgeScope Scope, string Version, int Characters);

/// <summary>Per-Turn Host capabilities. Runtime and UI never scan customization directories.</summary>
public interface ICustomizationAccess
{
    KnowledgeDocument LoadSkill(string id);
    KnowledgeDocument ReadSkillResource(string id, string relativePath);
    KnowledgeDocument ReadMemory(string id);
    IReadOnlyList<MemoryMatch> SearchMemory(string query, string scope);
    MemoryWriteResult WriteMemory(string scope, string name, string text, string? expectedVersion, CancellationToken cancellationToken);
    IReadOnlyList<KnowledgeDocument> PathRules(string relativePath);
}

public sealed record CustomizationSnapshot(string IndexText, ICustomizationAccess? Access)
{
    public static CustomizationSnapshot Empty { get; } = new("", null);
    public string? RequestedSkill { get; init; }
    internal ImmutableArray<TurnHook> Hooks { get; init; } = [];
}

internal static class SkillCommand
{
    internal static bool TryRead(string text, out string? skill)
    {
        skill = null;
        if (!text.StartsWith("/skill", StringComparison.Ordinal) || text.Length > 6 && !char.IsWhiteSpace(text[6])) return false;
        skill = text[6..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return true;
    }
}

internal static class CustomizationText
{
    internal const int IndexTokens = 2048;
    internal const int SkillTokens = 4096;
    internal const int MemoryTokens = 2048;
    internal const int LoadedSkillTokens = 8192;
    internal const int LoadedMemoryTokens = 4096;
    internal const int RuleTokens = 2048;
    internal const int MaxDocumentBytes = 64 * 1024;

    internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static int Tokens(string text) => (Encoding.UTF8.GetByteCount(text) + 3) / 4;

    internal static string Limit(string text, int tokens, out bool truncated)
    {
        var maxBytes = Math.Max(0, tokens) * 4;
        var bytes = 0;
        var chars = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > maxBytes) break;
            bytes += rune.Utf8SequenceLength;
            chars += rune.Utf16SequenceLength;
        }
        truncated = chars < text.Length;
        return text[..chars];
    }

    internal static string JsonError(string message) => JsonSerializer.Serialize(new { isError = true, message });

    internal static bool ValidMemoryName(string name) => !string.IsNullOrEmpty(name) && name.Length <= 80 && char.IsAsciiLetterOrDigit(name[0]) &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.') && !name.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    internal static bool MayStoreMemory(string text) => text is not null && Encoding.UTF8.GetByteCount(text) <= MaxDocumentBytes && !text.Contains('\0') &&
        !Regex.IsMatch(text, @"-----BEGIN (?:[A-Z ]+ )?PRIVATE KEY-----|\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}|sk-(?:proj-|svcacct-)?[A-Za-z0-9_-]{32,})\b", RegexOptions.CultureInvariant) &&
        !Regex.IsMatch(text, @"(?im)^\s*(?:api[_-]?key|access[_-]?token|password|client[_-]?secret)\s*[:=]\s*\S+", RegexOptions.CultureInvariant) &&
        McpCallProjection.SanitizeOutput(text) == text;
}
