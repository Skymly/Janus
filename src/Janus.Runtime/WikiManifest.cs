using System.Security.Cryptography;
using System.Text.Json;

namespace Janus.Runtime;

public sealed record WikiManifest(string ProductVersion, string ContentVersion, int IndexVersion, string Language);
internal sealed record WikiIndex(string Id, string Title, string Summary, string[] Aliases, string[] Sections);
internal sealed record WikiPackage(WikiManifest Manifest, WikiIndex[] Index, Dictionary<string, string> Articles)
{
    internal static string Revision(WikiIndex[] index, Dictionary<string, string> articles) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { index, articles })))[..16];
}
