using System.Text.Json;

namespace Janus.Runtime;

public sealed record WikiHit(string Id, string Title, string Summary, string? Section, string Version);
public sealed record WikiArticle(string Id, string Title, string Text, string Version);

public sealed class WikiCatalog
{
    private readonly WikiPackage _package;
    public static WikiCatalog Current { get; } = Load(typeof(WikiCatalog).Assembly.GetManifestResourceStream("Janus.Wiki.json"));
    public WikiManifest Manifest => _package.Manifest;
    public int Count => _package.Index.Length;
    private WikiCatalog(WikiPackage package) => _package = package;

    internal static WikiCatalog Load(Stream? stream)
    {
        using (stream)
        {
            try
            {
                if (stream != null && JsonSerializer.Deserialize<WikiPackage>(stream) is
                    { Manifest: { IndexVersion: 1, Language: "zh-CN" } edition, Index: { Length: > 0 } rows, Articles: { } articles } pack
                    && edition.ProductVersion == AssemblyMeta.Project.Version &&
                    edition.ContentVersion == WikiPackage.Revision(rows, articles) &&
                    rows.All(row => row != null && row.Aliases != null && row.Sections != null && row.Id != null &&
                        articles.TryGetValue(row.Id, out var text) && !string.IsNullOrWhiteSpace(text)))
                    return new WikiCatalog(pack);
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
            return new WikiCatalog(new(new("", "", 0, ""), [], []));
        }
    }

    public WikiArticle? Read(string id, string? section = null)
    {
        if (string.IsNullOrEmpty(id) || !_package.Articles.TryGetValue(id, out var body)) return null;
        var row = _package.Index.FirstOrDefault(r => r.Id == id);
        if (row == null) return null;
        if (!string.IsNullOrEmpty(section))
        {
            if (!row.Sections.Contains(section)) return null;
            var start = body.IndexOf("\n## " + section + "\n", StringComparison.Ordinal);
            if (start < 0) return null;
            var end = body.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
            body = body[(start + 1)..(end < 0 ? body.Length : end)].Trim();
        }
        return new(id, row.Title, body, Manifest.ProductVersion);
    }

    public IReadOnlyList<WikiHit> Search(string query, int limit = 5)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 256) return [];
        var q = query.Trim();
        var terms = WikiSearch.Terms(q);
        return _package.Index.Select(row => WikiSearch.Score(row, _package.Articles[row.Id], q, terms))
            .Where(match => match.Score > 0)
            .OrderByDescending(match => match.Score).ThenBy(match => match.Row.Id, StringComparer.Ordinal)
            .Take(Math.Clamp(limit, 1, 10))
            .Select(match => new WikiHit(match.Row.Id, match.Row.Title, match.Row.Summary, match.Section, Manifest.ProductVersion))
            .ToArray();
    }
}

internal static class WikiSearch
{
    internal static string[] Terms(string query)
    {
        var terms = new HashSet<string>(query.Split([' ', ',', '?', '？', '，'], StringSplitOptions.RemoveEmptyEntries),
            StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < query.Length; i++)
            if (query[i] >= '\u4e00' && query[i-1] >= '\u4e00') terms.Add(query.Substring(i-1, 2));
        return terms.ToArray();
    }

    internal static (WikiIndex Row, int Score, string? Section) Score(WikiIndex row, string body, string query, string[] terms)
    {
        const StringComparison cmp = StringComparison.OrdinalIgnoreCase;
        var score = row.Id.Equals(query, cmp) || row.Title.Equals(query, cmp) || row.Aliases.Any(a => a.Equals(query, cmp))
            ? 10000 : 0;
        foreach (var term in terms)
            score += row.Title.Contains(term, cmp) || row.Aliases.Any(a => a.Contains(term, cmp)) ? 10 :
                row.Id.Contains(term, cmp) ? 5 : body.Contains(term, cmp) ? 1 : 0;
        var section = row.Sections.FirstOrDefault(s => terms.Any(t => s.Contains(t, cmp)));
        return (row, score, section);
    }
}
