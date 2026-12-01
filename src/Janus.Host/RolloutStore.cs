using System.Text.Json;
using System.Text.Json.Serialization;
using Janus.Ahp;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host;

internal sealed class RolloutStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _path;
    private readonly object _gate = new();

    public RolloutStore(string path)
    {
        _path = path;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    public void Append(AhpAction action, long? timestampUtc = null)
    {
        var line = JsonSerializer.Serialize(Codec.toDtoAt(timestampUtc, action), JsonOptions);
        lock (_gate)
        {
            File.AppendAllText(_path, line + Environment.NewLine);
        }
    }

    public IReadOnlyList<AhpAction> ReadAll() =>
        ReadAllStamped().Select(entry => entry.Action).ToList();

    public IReadOnlyList<(AhpAction Action, long? TimestampUtc)> ReadAllStamped()
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        var entries = new List<(AhpAction, long?)>();
        foreach (var line in File.ReadAllLines(_path))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var dto = JsonSerializer.Deserialize<Codec.ActionDto>(line, JsonOptions);
                if (dto is not null)
                {
                    entries.Add((Codec.ofDto(dto), dto.TimestampUtc));
                }
            }
            catch
            {
                // Skip corrupt or unknown lines so a bad jsonl row cannot brick Host resume.
            }
        }

        return entries;
    }
}
