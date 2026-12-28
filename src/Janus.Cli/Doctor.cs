using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Cli;

public static class Doctor
{
    public static string Inspect(string directory, int port, string config, string credentials)
    {
        var lines = new List<string> { $"Janus {JanusBuildInfo.Current.Version} | {DateTimeOffset.UtcNow:O}" };
        void Check(string label, Func<string> inspect, string article)
        {
            string result;
            try { result = inspect(); }
            catch (JsonException) { result = "invalid format"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NetworkInformationException
                or ArgumentException or NotSupportedException or InvalidOperationException)
            { result = "unknown (query failed)"; }
            var help = WikiCatalog.Current.Read(article);
            lines.Add($"{label}: {result}" + (help == null ? "" : $" | {article} - {help.Title}"));
        }
        Check("data", () =>
        {
            if (!Directory.Exists(directory)) return "missing or inaccessible";
            _ = Directory.EnumerateFileSystemEntries(directory).FirstOrDefault();
            return "readable; write access unknown";
        }, "gateway.start");
        Check("port", () => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Any(e => e.Port == port && (e.Address.Equals(IPAddress.Loopback) || e.Address.Equals(IPAddress.Any)))
            ? "occupied; owner unknown" : "no listener observed", "troubleshooting.port");
        Check("gateway", () =>
        {
            var path = Path.Combine(directory, "gateway.json");
            if (!File.Exists(path)) return "unknown";
            if (new FileInfo(path).Length > 4096) return "invalid metadata";
            var info = JsonSerializer.Deserialize<GatewayInfo>(File.ReadAllBytes(path), JsonSerializerOptions.Web);
            if (info == null || info.Port != port) return "port mismatch";
            return info.Version == JanusBuildInfo.Current.Version ? "version matches; readiness unknown" : "version mismatch";
        }, "gateway.reconnect");
        Check("AHP credential", () =>
        {
            var token = Path.Combine(directory, "ahp-token");
            if (!File.Exists(token)) return "missing";
            if (new FileInfo(token).Length > 128) return "invalid format";
            var value = File.ReadAllText(token).Trim();
            return value.Length == 64 && value.All(char.IsAsciiHexDigit) ? "format valid; acceptance unknown" : "invalid format";
        }, "gateway.authentication");
        Check("providers", () =>
        {
            if (!File.Exists(config)) return "not found; environment unknown";
            if (new FileInfo(config).Length > 1024 * 1024) return "unknown (size limit)";
            var text = File.ReadAllText(config);
            using var document = JsonDocument.Parse(text, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return "invalid format";
            _ = ProviderCatalog.Parse(text);
            return "readable; connectivity unknown";
        }, "providers.setup");
        Check("provider credentials", () =>
        {
            if (!Directory.Exists(credentials)) return "unknown";
            var files = Directory.EnumerateFiles(credentials, "*.bin");
            var custom = Path.Combine(credentials, "custom");
            if (Directory.Exists(custom)) files = files.Concat(Directory.EnumerateFiles(custom, "*.bin"));
            var sample = files.Take(128).ToArray();
            if (sample.Length == 0) return "unknown";
            return sample.Any(f => new FileInfo(f).Length is 0 or > 65536)
                ? "unexpected file size" : "bounded files present; validity unknown";
        }, "providers.credentials");
        return string.Join(Environment.NewLine, lines);
    }
}
