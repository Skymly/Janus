namespace Janus.Runtime;

/// <summary>One reader per Turn; concurrent read-only tools share a single allowance.</summary>
internal sealed class WikiReader(WikiCatalog catalog)
{
    private readonly HashSet<(string Id, string Section)> _seen = [];
    private int _remaining = 8000;

    public string SearchWiki(string query, int limit = 5)
    {
        var matches = catalog.Search(query, limit);
        if (matches.Count == 0) return catalog.Count == 0 ? "Official Wiki unavailable." : "No official Wiki matches.";
        var text = string.Join("\n", matches.Select(hit =>
            $"{hit.Id} | {hit.Title} | {hit.Section ?? "-"} | {hit.Summary}"));
        lock (_seen) return Take($"Official Janus Wiki {catalog.Manifest.ProductVersion}\n{text}", 1000);
    }

    public string ReadWiki(string id, string? section = null)
    {
        var article = catalog.Read(id, section);
        if (article == null) return "Unknown official Wiki ID or section.";
        lock (_seen)
        {
            var parts = article.Text.Split("\n## ");
            var fresh = new List<string>();
            foreach (var part in parts)
            {
                var name = part.StartsWith("## ") ? part[3..].Split('\n')[0] :
                    part.Contains('\n') ? part.Split('\n')[0].Trim() : "";
                if (_seen.Add((id, name))) fresh.Add(part);
            }
            if (fresh.Count == 0) return "Wiki section already supplied in this Turn.";
            return Take($"Official Janus Wiki {article.Version} | {article.Id} | {article.Title}\n" +
                string.Join("\n## ", fresh), 4000);
        }
    }

    private string Take(string text, int limit)
    {
        if (_remaining < 16) return "[Wiki budget exhausted; truncated]";
        var excerpt = CustomizationText.Limit(text, Math.Min(limit, _remaining) - 12, out var truncated);
        if (truncated) excerpt += "\n[Wiki excerpt truncated]";
        _remaining -= CustomizationText.Tokens(excerpt);
        return excerpt;
    }
}
