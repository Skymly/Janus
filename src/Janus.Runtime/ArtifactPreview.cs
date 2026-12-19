using System.Xml;
using System.Xml.Linq;
using System.Text.RegularExpressions;
using System.Text;
using SkiaSharp;
using Svg.Skia;

namespace Janus.Runtime;

public sealed record PreviewImage(string Format, int Width, int Height, byte[] Png, int Elements = 0)
{
    public string Description => $"{Format} · {Width} × {Height}" +
        (Elements > 0 ? $" · {Elements} elements · local references resolved" : "");
}

/// <summary>Offline raster preview shared by the desktop and the Runtime. No WebView, scripts or resource fetches.</summary>
public static class ArtifactPreview
{
    private const int MaxFile = 8 * 1024 * 1024;
    private static readonly HashSet<string> StaticElements = new(StringComparer.Ordinal)
    {
        "svg", "title", "desc", "g", "defs", "symbol", "use", "path", "rect", "line", "circle", "ellipse",
        "polyline", "polygon", "linearGradient", "radialGradient", "stop", "clipPath", "text", "tspan"
    };
    private static readonly Regex LocalUrl = new(@"^url\(\s*#([A-Za-z0-9_.:-]+)\s*\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".svg" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp";

    public static PreviewImage Render(string workspace, string path)
    {
        var full = WorkspacePath.Resolve(workspace, path);
        using var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (input.Length is <= 0 or > MaxFile) throw new InvalidDataException("Image must be between 1 byte and 8 MiB.");
        var bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return RenderSvg(bytes);
        var format = WorkspaceText.MediaType(bytes);
        if (format?.StartsWith("image/", StringComparison.Ordinal) != true) throw new InvalidDataException("Unsupported raster image.");
        using var codec = SKCodec.Create(new MemoryStream(bytes)) ?? throw new InvalidDataException("Invalid image.");
        var info = codec.Info;
        CheckSize(info.Width, info.Height);
        using var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidDataException("Could not decode image.");
        return Draw(format, info.Width, info.Height, canvas => canvas.DrawBitmap(bitmap, 0, 0));
    }

    internal static void CheckSize(int width, int height)
    {
        if (width is < 1 or > 16384 || height is < 1 or > 16384 || (long)width * height > 16_000_000)
            throw new InvalidDataException("Invalid or oversized canvas.");
    }

    private static PreviewImage Draw(string format, int width, int height, Action<SKCanvas> paint, int elements = 0)
    {
        CheckSize(width, height);
        var scale = Math.Min(1f, 1280f / Math.Max(width, height));
        using var surface = SKSurface.Create(new SKImageInfo(Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale))));
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.Scale(scale);
        paint(surface.Canvas);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new(format, width, height, data.ToArray(), elements);
    }

    private static PreviewImage RenderSvg(byte[] bytes)
    {
        using var reader = XmlReader.Create(new MemoryStream(bytes), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2_000_000
        });
        var document = XDocument.Load(reader);
        var root = document.Root ?? throw new InvalidDataException("Missing SVG root.");
        if (root.Name.LocalName != "svg" || root.Name.NamespaceName is not ("" or "http://www.w3.org/2000/svg"))
            throw new InvalidDataException("Expected SVG document.");
        var ids = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var links = new Dictionary<XElement, List<string>>();
        int count = 0;
        foreach (var node in root.DescendantsAndSelf())
        {
            if (++count > 10000 || node.Ancestors().Take(65).Count() > 64 ||
                node.Name.Namespace != root.Name.Namespace || !StaticElements.Contains(node.Name.LocalName))
                throw new InvalidDataException("Unsupported or complex SVG. Only static geometry is allowed.");
            if (node.Attribute("id") is { } id && !ids.TryAdd(id.Value, node)) throw new InvalidDataException("Duplicate SVG id.");
            foreach (var attribute in node.Attributes())
            {
                if (attribute.IsNamespaceDeclaration) continue;
                var key = attribute.Name.LocalName.ToLowerInvariant();
                var value = attribute.Value.Trim();
                if (key.StartsWith("on") || key is "style" or "src" or "base" ||
                    value.Contains('\\') || value.Contains("/*", StringComparison.Ordinal))
                    throw new InvalidDataException("Active content and inline CSS are unavailable in static previews.");
                string? reference = null;
                if (key == "href")
                {
                    if (!value.StartsWith('#')) throw new InvalidDataException("External SVG references are disabled.");
                    reference = value[1..];
                }
                else if (value.Contains("url", StringComparison.OrdinalIgnoreCase))
                {
                    var match = LocalUrl.Match(value);
                    if (!match.Success) throw new InvalidDataException("Only local SVG paint references are supported.");
                    reference = match.Groups[1].Value;
                }
                if (reference is not null)
                {
                    if (!links.TryGetValue(node, out var targets)) links[node] = targets = [];
                    targets.Add(reference);
                }
            }
        }
        var stack = new HashSet<XElement>();
        int expanded = 0;
        void Visit(XElement element)
        {
            if (!stack.Add(element) || stack.Count > 96 || ++expanded > 50_000)
                throw new InvalidDataException("Recursive or oversized SVG reference graph.");
            if (links.TryGetValue(element, out var targets))
                foreach (var target in targets.Distinct())
                    Visit(ids.TryGetValue(target, out var e) ? e : throw new InvalidDataException("Missing SVG reference."));
            foreach (var child in element.Elements()) Visit(child);
            stack.Remove(element);
        }
        Visit(root);
        foreach (var pi in root.DescendantNodes().OfType<XProcessingInstruction>().ToArray()) pi.Remove();
        using var svg = new SKSvg();
        using var buffer = new MemoryStream(Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting)));
        var picture = svg.Load(buffer) ?? throw new InvalidDataException("Cannot render SVG.");
        return Draw("image/svg+xml", (int)Math.Ceiling(picture.CullRect.Width), (int)Math.Ceiling(picture.CullRect.Height),
            canvas => canvas.DrawPicture(picture), count);
    }
}
