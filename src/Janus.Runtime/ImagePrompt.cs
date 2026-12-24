using Microsoft.Extensions.AI;
using SkiaSharp;

namespace Janus.Runtime;

/// <summary>One transient input, owned by the pending or active Turn. Only the
/// description belongs in the reducer; Parts are exclusive to the authenticated
/// submission request and the consenting model's current context.</summary>
public sealed class ImagePrompt
{
    internal const int ByteLimit = 2 * 1024 * 1024;
    internal const int PartLimit = 64;
    internal const string Intent = "images";
    internal readonly record struct Part(string? Text = null, byte[]? Png = null);
    internal IReadOnlyList<Part> Parts { get; }
    internal IReadOnlyList<PreviewImage> Images { get; }
    internal string Description => $"[图片请求 · {Images.Count} 张 PNG · 输入仅本轮有效，未保存]";

    // Both ACP and the AHP receiver validate before admitting the prompt. This
    // also leaves room for escaped text in AHP's 4 MiB message envelope.
    internal ImagePrompt(Part[] parts)
    {
        if (parts.Length is 0 or > PartLimit) throw new InvalidDataException("Invalid image prompt block count.");
        var images = new List<PreviewImage>();
        int bytes = 0, chars = 0;
        foreach (var part in parts)
        {
            if (part is { Text: { } text, Png: null })
            {
                if (text.Length > 131072 - chars) throw new InvalidDataException("Too much text in the image prompt.");
                chars += text.Length;
                continue;
            }
            if (part is not { Png: { Length: > 0 } png, Text: null })
                throw new InvalidDataException("Expected a text block or PNG data.");
            if (images.Count >= 8 || png.Length > ByteLimit - bytes)
                throw new InvalidDataException("Image budget exceeded (8 PNGs, 2 MiB total).");
            bytes += png.Length;
            images.Add(Validate(png));
        }
        if (images.Count == 0) throw new InvalidDataException("Missing image data.");
        Parts = parts;
        Images = images;
    }

    internal static PreviewImage Validate(byte[] png)
    {
        // SKBitmap.Decode can accept an incomplete input. Require the PNG end
        // chunk and a full decode, with dimensions checked before allocating.
        ReadOnlySpan<byte> end = [0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130];
        if (WorkspaceText.MediaType(png) != "image/png" || !png.AsSpan().EndsWith(end))
            throw new InvalidDataException("Invalid or incomplete PNG.");
        using var codec = SKCodec.Create(new MemoryStream(png)) ?? throw new InvalidDataException("Invalid PNG.");
        var info = codec.Info;
        ArtifactPreview.CheckSize(info.Width, info.Height);
        using var bitmap = new SKBitmap(info);
        if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("Invalid or incomplete PNG.");
        return new("image/png", info.Width, info.Height, png);
    }

    internal ChatMessage ToMessage() => new(ChatRole.User, Parts.Select<Part, AIContent>(part =>
        part.Png is { } png ? new DataContent(png, "image/png") : new TextContent(part.Text!)).ToList());
}
