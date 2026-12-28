using System.Text.Json;

namespace Janus.Host;

public sealed record GatewayInfo(Guid InstanceId, int Pid, int Port, string Version, bool Scripted);

internal sealed class GatewayLease : IDisposable
{
    private readonly FileStream _owner;
    private readonly string _metadata;
    internal Guid InstanceId { get; } = Guid.NewGuid();

    internal GatewayLease(string directory)
    {
        _metadata = Path.Combine(directory, "gateway.json");
        _owner = TryLock(directory, "gateway.lock")
            ?? throw new InvalidOperationException("A Gateway already owns this data directory. Check JANUS_AHP_PORT.");
        try { File.Delete(_metadata); }
        catch { _owner.Dispose(); throw; }
    }

    internal static FileStream? TryLock(string directory, string name)
    {
        Directory.CreateDirectory(directory);
        try { return File.Open(Path.Combine(directory, name), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 11 or 35) { return null; }
    }

    internal void Publish(int port, bool scripted)
    {
        var info = new GatewayInfo(InstanceId, Environment.ProcessId, port, JanusBuildInfo.Current.Version, scripted);
        var temp = _metadata + "." + InstanceId.ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(info, AhpJson.Options));
            File.Move(temp, _metadata, true);
        }
        finally { File.Delete(temp); }
    }

    internal static GatewayInfo? Read(string directory)
    {
        try
        {
            using var input = File.Open(Path.Combine(directory, "gateway.json"), FileMode.Open,
                FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<GatewayInfo>(input, AhpJson.Options);
        }
        catch (FileNotFoundException) { return null; }
        catch (JsonException) { return null; }
    }

    public void Dispose()
    {
        try { File.Delete(_metadata); }
        finally { _owner.Dispose(); }
    }
}
