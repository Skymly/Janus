using System.Text.Json;
using System.Text.Json.Serialization;
using Janus.Ahp;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host;

/// <summary>Only the private disk log uses deltas. AHP subscribers still receive complete Items.</summary>
internal sealed class RolloutStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly record struct Key(string Session, string Turn, string Id, string Kind);
    private sealed record Frame(Key Key, string Text, AhpAction Action, long? Time, string? Command = null)
    {
        public static Frame? From(AhpAction action, long? time)
        {
            if (action is not AhpAction.ItemUpserted a) return null;
            Key Id(string id, string kind) => new(a.sessionId, a.turnId, id, kind);
            return a.item switch
            {
                Item.Reasoning r => new(Id(r.id, "Reasoning"), r.text, action, time),
                Item.AgentMessage m => new(Id(m.id, "AgentMessage"), m.text, action, time),
                Item.CommandExecution c when c.status.IsRunning =>
                    new(Id(c.id, "CommandExecution"), c.output, action, time, c.command),
                _ => null
            };
        }

        public Frame Extend(string suffix, long? time)
        {
            var text = Text + suffix;
            var item = Key.Kind switch
            {
                "Reasoning" => Item.NewReasoning(Key.Id, text),
                "AgentMessage" => Item.NewAgentMessage(Key.Id, text),
                _ => Item.NewCommandExecution(Key.Id, Command!, CommandStatus.Running, text)
            };
            return new(Key, text, AhpAction.NewItemUpserted(Key.Session, Key.Turn, item), time, Command);
        }
    }

    private readonly string _path;
    private readonly object _gate = new();
    private readonly Dictionary<Key, (Frame Last, int Checkpoint)> _streams = [];
    private readonly Timer _timer;
    private Frame? _pending;
    private bool _needsNewline;
    private bool _disposed;

    public RolloutStore(string path)
    {
        _path = path;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        if (File.Exists(path))
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > 0)
            {
                stream.Seek(-1, SeekOrigin.End);
                _needsNewline = stream.ReadByte() != '\n';
            }
        }
        _timer = new Timer(_ => FlushIdle());
    }

    public void Append(AhpAction action, long? timestampUtc = null)
    {
        var next = Frame.From(action, timestampUtc);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pending is not null && _pending.Key != next?.Key) FlushPending();
            if (next is not null)
            {
                if (!_streams.TryGetValue(next.Key, out var previous) ||
                    previous.Last.Command != next.Command ||
                    !next.Text.StartsWith(previous.Last.Text, StringComparison.Ordinal))
                {
                    WriteFull(action, timestampUtc);
                    _pending = null;
                    _streams[next.Key] = (next, next.Text.Length);
                }
                else
                {
                    if (_pending is null) _timer.Change(250, Timeout.Infinite);
                    _pending = next;
                    if (next.Text.Length - previous.Last.Text.Length >= 4096) FlushPending();
                }
                return;
            }

            var dto = Codec.toDtoAt(timestampUtc, action);
            if (EndsTurn(dto))
            {
                // Seal incomplete delta chains with a self-contained, legacy-readable final version.
                foreach (var (key, frame) in _streams.Where(p => p.Key.Session == dto.ThreadId && p.Key.Turn == dto.TurnId).ToArray())
                {
                    if (frame.Last.Text.Length != frame.Checkpoint) WriteFull(frame.Last.Action, frame.Last.Time);
                    _streams.Remove(key);
                }
            }
            else if (dto.Type == "ItemUpserted" && dto.ItemKind == "CommandExecution")
                _streams.Remove(new(dto.ThreadId, dto.TurnId, dto.ItemId, dto.ItemKind));
            Write(JsonSerializer.Serialize(dto, JsonOptions), dto.ItemKind is "ToolCall" or "FileChange" or "CommandExecution"
                || dto.Type == "ApprovalResolved");
        }
    }

    private static bool EndsTurn(Codec.ActionDto dto) => dto.Type is "TurnCompleted" or "TurnAborted" or "TurnFailed";
    private void WriteFull(AhpAction action, long? time) => Write(JsonSerializer.Serialize(Codec.toDtoAt(time, action), JsonOptions));

    private void Write(string line, bool checkpoint = false)
    {
        var record = (_needsNewline ? Environment.NewLine : "") + line + Environment.NewLine;
        if (checkpoint)
        {
            using var file = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read);
            file.Write(System.Text.Encoding.UTF8.GetBytes(record));
            file.Flush(flushToDisk: true);
        }
        else File.AppendAllText(_path, record);
        _needsNewline = false;
    }

    private void FlushPending()
    {
        if (_pending is not { } frame) return;
        var key = frame.Key;
        var (last, checkpoint) = _streams[key];
        var offset = last.Text.Length;
        // Geometrically spaced checkpoints keep total full-row bytes linear.
        if (frame.Text.Length >= Math.Max(4096, checkpoint * 2L) ||
            (offset > 0 && char.IsHighSurrogate(last.Text[^1])))
        {
            WriteFull(frame.Action, frame.Time);
            checkpoint = frame.Text.Length;
        }
        else
        {
            Write(JsonSerializer.Serialize(new
            {
                type = "StreamDelta", threadId = key.Session, turnId = key.Turn, itemId = key.Id,
                itemKind = key.Kind, count = offset, itemText = frame.Text[offset..], timestampUtc = frame.Time
            }));
        }
        _streams[key] = (frame, checkpoint);
        _pending = null;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private void FlushIdle()
    {
        lock (_gate)
        {
            if (_disposed) return;
            try { FlushPending(); }
            // Keep pending data. The next ordered append or dispose retries synchronously.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
            if (_pending is { } pending) WriteFull(pending.Action, pending.Time);
            _streams.Clear();
        }
    }

    public IEnumerable<(AhpAction Action, long? TimestampUtc)> ReadAllStamped()
    {
        if (!File.Exists(_path)) yield break;
        using var reader = File.OpenText(_path);
        // Startup only: attempts are complete snapshots, never text deltas.
        // Keep the last non-null touch just as Reducer.applyAt would.
        (Key Key, AhpAction Action, long? Time)? pending=null;
        foreach (var entry in Decode(reader))
        {
            if (entry.Action is AhpAction.ItemUpserted { item:Item.ModelAttempt attempt } update)
            {
                var key=new Key(update.sessionId,update.turnId,attempt.id,"ModelAttempt");
                if (pending is { } previous && previous.Key!=key)
                    yield return (previous.Action,previous.Time);
                pending=(key,entry.Action,entry.Time ?? (pending?.Key==key ? pending?.Time : null));
                continue;
            }
            if (pending is { } last) yield return (last.Action,last.Time);
            pending=null;
            yield return entry;
        }
        if (pending is { } tail) yield return (tail.Action,tail.Time);
    }

    // Coalesce adjacent versions before reducing. Do not move an update past another Item,
    // a Fork, a Rollback, a timestamped action or a change in Turn/Session.
    internal static IEnumerable<(AhpAction Action, long? Time)> Decode(TextReader reader, bool strict = false,
        TextWriter? export = null, bool merge = true)
    {
        Dictionary<Key, Frame> streams = [];
        Frame? pending = null;
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            Codec.ActionDto dto;
            AhpAction action;
            Frame? current;
            try
            {
                dto = JsonSerializer.Deserialize<Codec.ActionDto>(line, JsonOptions) ?? throw new JsonException();
                if (dto.Type == "StreamDelta")
                {
                    var key = new Key(dto.ThreadId, dto.TurnId, dto.ItemId, dto.ItemKind);
                    if (!streams.TryGetValue(key, out var last) || last.Text.Length != dto.Count || dto.ItemText is null)
                        throw new InvalidDataException("Missing rollout checkpoint.");
                    current = last.Extend(dto.ItemText, dto.TimestampUtc);
                    action = current.Action;
                }
                else
                {
                    action = Codec.ofDto(dto);
                    current = Frame.From(action, dto.TimestampUtc);
                }
            }
            catch (Exception ex) when (!strict && ex is not OutOfMemoryException)
            {
                // Unknown or torn rows must not prevent recovery of later independent checkpoints.
                continue;
            }
            if (pending is not null && (!merge || pending.Key != current?.Key))
            {
                export?.WriteLine(JsonSerializer.Serialize(Codec.toDtoAt(pending.Time, pending.Action), JsonOptions));
                yield return (pending.Action, pending.Time);
            }
            pending = current;
            if (current is not null)
            {
                streams[current.Key] = current;
                continue;
            }
            if (EndsTurn(dto))
                foreach (var key in streams.Keys.Where(k => k.Session == dto.ThreadId && k.Turn == dto.TurnId).ToArray())
                    streams.Remove(key);
            else if (dto.Type == "ItemUpserted" && dto.ItemKind == "CommandExecution")
                streams.Remove(new(dto.ThreadId, dto.TurnId, dto.ItemId, dto.ItemKind));
            export?.WriteLine(line);
            yield return (action, dto.TimestampUtc);
        }
        if (pending is not null)
        {
            export?.WriteLine(JsonSerializer.Serialize(Codec.toDtoAt(pending.Time, pending.Action), JsonOptions));
            yield return (pending.Action, pending.Time);
        }
    }
}
