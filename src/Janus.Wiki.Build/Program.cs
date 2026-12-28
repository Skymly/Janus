using System.Text.Json;
using System.Text.RegularExpressions;
using Janus.Runtime;

var articles = new Dictionary<string, string>(StringComparer.Ordinal);
var index = new List<WikiIndex>();
foreach (var path in Directory.EnumerateFiles(args[0], "*.md", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
{
    var id = Path.ChangeExtension(Path.GetRelativePath(args[0], path), null).Replace(Path.DirectorySeparatorChar, '.');
    var text = File.ReadAllText(path).ReplaceLineEndings("\n").Trim();
    var lines = text.Split('\n');
    if (!Regex.IsMatch(id, @"^[a-z-]+\.[a-z0-9-]+$") || lines.Length < 6 || !lines[0].StartsWith("# ") ||
        !lines[1].StartsWith("> ") || string.IsNullOrWhiteSpace(lines[3]) || text.Length > 64000 ||
        Regex.IsMatch(text, @"(?i)PRIVATE KEY|sk-[\w-]{16,}|gh[pousr]_\w{16,}|bearer\s+[\w.-]{12,}|(?:api[_-]?key|password|access[_-]?token|secret)\s*[:=]\s*\S+"))
        throw new InvalidDataException($"Invalid or sensitive article: {id}");
    var sections = lines.Where(s => s.StartsWith("## ")).Select(s => s[3..].Trim()).ToArray();
    if (sections.Length == 0 || sections.Distinct().Count() != sections.Length || sections.Contains(""))
        throw new InvalidDataException($"Invalid sections: {id}");
    if (id.StartsWith("troubleshooting.") && !sections.SequenceEqual(
        ["症状", "适用条件", "可能原因", "只读检查", "判断依据", "处理建议", "风险", "验证方法"]))
        throw new InvalidDataException($"Missing troubleshooting steps: {id}");
    index.Add(new WikiIndex(id, lines[0][2..], lines[3], lines[1][2..].Split('|', StringSplitOptions.TrimEntries), sections));
    articles.Add(id, string.Join('\n', lines.Skip(3)));
}
foreach (var (id, body) in articles)
    foreach (Match link in Regex.Matches(body, @"\]\(([^)]*)\)"))
        if (!articles.ContainsKey(link.Groups[1].Value)) throw new InvalidDataException($"Broken wiki link in {id}");
var rows = index.ToArray();
var manifest = new WikiManifest(args[2], WikiPackage.Revision(rows, articles), 1, "zh-CN");
var output = JsonSerializer.Serialize(new WikiPackage(manifest, rows, articles));
if (!File.Exists(args[1]) || File.ReadAllText(args[1]) != output) File.WriteAllText(args[1], output);
