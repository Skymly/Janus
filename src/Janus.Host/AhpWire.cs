using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Janus.Ahp;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host;

internal static class AhpJson
{
    public const string ProtocolVersion = "janus-ahp/1";

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Request(long id, string method, object? @params) =>
        JsonSerializer.Serialize(new JsonRpcRequest
        {
            Jsonrpc = "2.0",
            Id = id,
            Method = method,
            Params = @params
        }, Options);

    public static string Response(object? id, object result) =>
        JsonSerializer.Serialize(new JsonRpcResponse
        {
            Jsonrpc = "2.0",
            Id = id,
            Result = result
        }, Options);

    public static string Notification(string method, object @params) =>
        JsonSerializer.Serialize(new JsonRpcRequest
        {
            Jsonrpc = "2.0",
            Method = method,
            Params = @params
        }, Options);

    public static object? ReadId(JsonNode? message)
    {
        if (message?["id"] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<long>(out var number))
        {
            return number;
        }

        if (value.TryGetValue<string>(out var text))
        {
            return text;
        }

        return null;
    }
}

internal sealed class JsonRpcRequest
{
    public string Jsonrpc { get; set; } = "2.0";
    public object? Id { get; set; }
    public string Method { get; set; } = "";
    public object? Params { get; set; }
}

internal sealed class JsonRpcResponse
{
    public string Jsonrpc { get; set; } = "2.0";
    public object? Id { get; set; }
    public object? Result { get; set; }
}

internal sealed class InitializeResult
{
    public string ProtocolVersion { get; set; } = AhpJson.ProtocolVersion;
    public string SessionId { get; set; } = "";
}

internal sealed class SubscribeResult
{
    public long Seq { get; set; }
    public SessionSnapshotDto Snapshot { get; set; } = new();
}

internal sealed class ActionNotice
{
    public long Seq { get; set; }
    public Codec.ActionDto Action { get; set; } = Codec.emptyDto;
}

internal sealed class ThreadIdResult
{
    public string? ThreadId { get; set; }
    public bool Ok { get; set; } = true;
    public string? Error { get; set; }
}

internal sealed class OkResult
{
    public bool Ok { get; set; }
    public string? Error { get; set; }

    public static OkResult Success() => new() { Ok = true };

    public static OkResult Fail(string? error) => new() { Ok = false, Error = error };
}

internal sealed class SessionSnapshotDto
{
    public string Id { get; set; } = "";
    public string? FocusedThreadId { get; set; }
    public ThreadSnapshotDto[] Threads { get; set; } = [];
    public ChangesetSnapshotDto[] Changesets { get; set; } = [];
}

internal sealed class ChangesetSnapshotDto
{
    public string Id { get; set; } = "";
    public string ThreadId { get; set; } = "";
    public string TurnId { get; set; } = "";
    public ChangesetFileSnapshotDto[] Files { get; set; } = [];
}

internal sealed class ChangesetFileSnapshotDto
{
    public string Path { get; set; } = "";
    public string Patch { get; set; } = "";
    public string Status { get; set; } = "";
}

internal sealed class ThreadSnapshotDto
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Workspace { get; set; } = "";
    public string Mode { get; set; } = "coding";
    public string? ForkedFrom { get; set; }
    public string? QueuedText { get; set; }
    public TurnSnapshotDto[] Turns { get; set; } = [];
}

internal sealed class TurnSnapshotDto
{
    public string Id { get; set; } = "";
    public string Status { get; set; } = "";
    public string? Error { get; set; }
    public Codec.ItemDto[] Items { get; set; } = [];
}

internal static class AhpSnapshot
{
    public static SessionSnapshotDto Write(Session session) =>
        new()
        {
            Id = session.Id,
            FocusedThreadId = OptionModule.ToObj(session.FocusedThreadId),
            Threads = session.Threads.Select(WriteThread).ToArray(),
            Changesets = session.Changesets.Select(WriteChangeset).ToArray()
        };

    public static Session Read(SessionSnapshotDto dto) =>
        new(
        dto.Id ?? "default",
        ListModule.OfSeq((dto.Threads ?? []).Select(ReadThread)),
        ListModule.OfSeq((dto.Changesets ?? []).Select(ReadChangeset)),
        ListModule.OfSeq(Array.Empty<Terminal>()),
        string.IsNullOrEmpty(dto.FocusedThreadId) ? FSharpOption<string>.None : FSharpOption<string>.Some(dto.FocusedThreadId));

    public static AhpAction ReadAction(JsonNode? node)
    {
        var dto = node.Deserialize<Codec.ActionDto>(AhpJson.Options) ?? throw new InvalidOperationException("Missing action.");
        return Codec.ofDto(dto);
    }

    private static ThreadSnapshotDto WriteThread(Janus.Ahp.Thread thread) =>
        new()
        {
            Id = thread.Id,
            Title = thread.Title,
            Workspace = thread.Workspace,
            Mode = thread.Mode,
            ForkedFrom = thread.ForkedFromOrNull,
            QueuedText = thread.QueuedTextOrNull,
            Turns = thread.Turns.Select(WriteTurn).ToArray()
        };

    private static TurnSnapshotDto WriteTurn(Turn turn) =>
        new()
        {
            Id = turn.Id,
            Status = turn.Status.ToString(),
            Error = turn.ErrorOrNull,
            Items = turn.Items.Select(Codec.itemToDto).ToArray()
        };

    private static Janus.Ahp.Thread ReadThread(ThreadSnapshotDto dto) =>
        new(
            dto.Id,
            dto.Title,
            dto.Workspace,
            string.IsNullOrWhiteSpace(dto.Mode) ? "coding" : dto.Mode,
            string.IsNullOrEmpty(dto.ForkedFrom) ? FSharpOption<string>.None : FSharpOption<string>.Some(dto.ForkedFrom),
            ListModule.OfSeq((dto.Turns ?? []).Select(ReadTurn)),
            string.IsNullOrEmpty(dto.QueuedText) ? FSharpOption<string>.None : FSharpOption<string>.Some(dto.QueuedText));

    private static Turn ReadTurn(TurnSnapshotDto dto) =>
        new(
            dto.Id,
            ReadTurnStatus(dto.Status),
            ListModule.OfSeq((dto.Items ?? []).Select(Codec.itemFromDto)),
            string.IsNullOrEmpty(dto.Error) ? FSharpOption<string>.None : FSharpOption<string>.Some(dto.Error));

    private static TurnStatus ReadTurnStatus(string? status) => status switch
    {
        "Completed" => TurnStatus.Completed,
        "Failed" => TurnStatus.Failed,
        "Aborted" => TurnStatus.Aborted,
        _ => TurnStatus.InProgress
    };

    private static FileChangeStatus ReadFileStatus(string? status) => status switch
    {
        "Applied" => FileChangeStatus.Applied,
        "Declined" => FileChangeStatus.Declined,
        _ => FileChangeStatus.Proposed
    };
    private static ChangesetSnapshotDto WriteChangeset(Changeset changeset) =>
        new()
        {
            Id = changeset.Id,
            ThreadId = changeset.ThreadId,
            TurnId = changeset.TurnId,
            Files = changeset.Files.Select(file => new ChangesetFileSnapshotDto
            {
                Path = file.Path,
                Patch = file.Patch,
                Status = file.Status.ToString()
            }).ToArray()
        };

    private static Changeset ReadChangeset(ChangesetSnapshotDto dto) =>
        new(
            dto.Id ?? "",
            dto.ThreadId ?? "",
            dto.TurnId ?? "",
            ListModule.OfSeq((dto.Files ?? []).Select(file =>
                new ChangesetFile(file.Path ?? "", file.Patch ?? "", ReadFileStatus(file.Status)))));
}
