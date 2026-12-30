using System.Collections.Concurrent;
using System.Text.Json;
using Janus.Protocols.Worker;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Host;

internal sealed class WorkerCapabilities(ProcessSessionExecutor owner, WorkerPipe pipe, Guid worker, CancellationToken token) : IDisposable
{
    private readonly ConcurrentDictionary<long, IDisposable> _leases = new();
    private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
    private int _pending;
    private TurnRequest Request => owner.Request;
    private long Epoch => owner.Start.Identity.Epoch;

    internal void Dispatch(Frame frame)
    {
        if (frame.Id <= 0 || Interlocked.Increment(ref _pending) > 64) throw new InvalidDataException();
        var stop = _stop.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                stop.ThrowIfCancellationRequested();
                var result = await InvokeAsync(frame, stop).ConfigureAwait(false);
                await pipe.SendAsync(worker, Epoch, "Ack", result, frame.Id).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                try
                {
                    if (frame.Method == "Model" && !stop.IsCancellationRequested)
                        await pipe.SendAsync(worker, Epoch, "ModelFailure", Classify(ex), frame.Id).ConfigureAwait(false);
                    else await pipe.SendAsync(worker, Epoch, "Denied", false, frame.Id).ConfigureAwait(false);
                }
                catch (Exception) when (stop.IsCancellationRequested) { }
            }
            finally { Interlocked.Decrement(ref _pending); }
        });
    }

    private async Task<object?> InvokeAsync(Frame frame, CancellationToken stop)
    {
        var data = frame.Data;
        string Field(string name) => data.GetProperty(name).GetString() ?? throw new InvalidDataException();
        var coordinator = WorkspaceCoordinator.Local;
        var access = Request.Customizations.Access;
        var children = Request.Subagents;
        switch (frame.Method)
        {
            case "GrantSource": return owner.Approvals.Source(Request.SessionId, frame.Read<ApprovalKind>());
            case "Diagnostics": return Request.Diagnostics!(frame.Read<string>());
            case "InitialChecks" when Request.InitialChecks is { } ledger:
                var offset = frame.Read<int>();
                if ((uint)offset >= ledger.History.Count) throw new InvalidDataException();
                return ledger.History.GetRange(offset, Math.Min(32, ledger.History.Count - offset));
            case "Lease":
            case "Reserve":
            case "Scan":
                var path = Runtime.WorkspacePath.Resolve(Request.Workspace, frame.Read<string>());
                if (_leases.Count >= 128) throw new InvalidOperationException();
                IDisposable? lease = frame.Method switch
                {
                    "Scan" => coordinator.TryScan(path),
                    "Reserve" when Request.WorkMode is not { AllowRunCommand: false } =>
                        await coordinator.ReserveAsync(path, stop).ConfigureAwait(false),
                    "Lease" when Request.WorkMode is not { AllowWriteFile: false } &&
                        Runtime.WorkspacePath.IsAllowedWritePath(Request.Workspace, path, Request.AllowedWritePaths) =>
                        await coordinator.AcquireAsync(path, stop).ConfigureAwait(false),
                    _ => throw new InvalidOperationException()
                };
                if (lease == null) return 0L;
                if (!_leases.TryAdd(frame.Id, lease)) { lease.Dispose(); throw new InvalidOperationException(); }
                if (stop.IsCancellationRequested && _leases.TryRemove(frame.Id, out var orphan)) orphan.Dispose();
                return frame.Id;
            case "Release":
                if (!_leases.TryRemove(frame.Read<long>(), out var held)) return false;
                using (held) return held is not IWorkspaceScan scan || scan.Finish();
            case "Frame": return Request.SaveFrame?.Invoke(frame.Read<byte[]>());
            case "Audit": return Request.AuditWorkspace?.Invoke(frame.Read<Dictionary<string, string>>(), stop);
            case "Skill": return access!.LoadSkill(frame.Read<string>());
            case "Resource": return access!.ReadSkillResource(Field("id"), Field("path"));
            case "Memory": return access!.ReadMemory(frame.Read<string>());
            case "Search": return access!.SearchMemory(Field("query"), Field("scope"));
            case "Rules": return access!.PathRules(frame.Read<string>());
            case "HookTrusted": return Request.Customizations.Hooks[frame.Read<int>()].IsTrusted();
            case "Hook" when Request.WorkMode is not { AllowRunCommand: false }:
                var call = frame.Read<HookCall>();
                var hook = Request.Customizations.Hooks[call.Handle];
                if (!hook.IsTrusted()) return new HookResult(HookOutcome.Revoked);
                using (var process = hook.Start(stop))
                {
                    if (process == null) return new HookResult(HookOutcome.Revoked);
                    var result = await HookProcess.RunAsync(process, hook.Stage, call.Input,
                        Math.Min(call.Timeout, hook.TimeoutMs ?? HookProcess.DefaultTimeoutMs),
                        Math.Min(call.Output, hook.OutputChars ?? 65536), stop).ConfigureAwait(false);
                    return result.Output != null && hook.ContainsSecret(result.Output) ? result with { Output = null } : result;
                }
            case "WriteMemory" when Request.WorkMode is not { AllowWriteFile: false }:
                return access!.WriteMemory(Field("scope"), Field("name"), Field("text"), data.GetProperty("version").GetString(), stop);
            case "McpList":
            case "McpCall":
                var client = owner.Capabilities.ResolveMcp(owner.Start.Identity, data.GetProperty("handle").GetInt32());
                if (frame.Method == "McpList")
                    return (await client.ListToolsAsync(stop)).Select(t => new ToolSchema(t.Name, t.Description, t.InputSchema)).ToArray();
                var value = await client.CallToolAsync(Field("name"), data.GetProperty("arguments"), stop);
                var payload = value.Payload.GetRawText();
                return client.ContainsSecret(payload) || client.Redact(payload) != payload
                    ? McpToolResult.Text("[redacted]", value.IsError).Payload : value.Payload;
            case "Spawn": return await children!.SpawnBatchAsync(frame.Read<SubagentSpec[]>(), stop);
            case "Children": return await children!.ListAsync(stop);
            case "ChildSteer": return await children!.SteerAsync(Field("id"), Field("message"), stop);
            case "ChildCancel": await children!.CancelAsync(frame.Read<string>(), stop); return true;
            case "ChildWait": return await children!.WaitBatchAsync(data.GetProperty("ids").Deserialize<string[]>(),
                data.GetProperty("timeout").Deserialize<int?>(), data.GetProperty("all").GetBoolean(), stop);
            case "Model":
                await ModelAsync(frame, stop).ConfigureAwait(false);
                return true;
            default: throw new InvalidDataException();
        }
    }

    private static ModelFailure Classify(Exception ex)
    {
        for (Exception? error = ex; error != null; error = error.InnerException)
        {
            if (error is KiloRejectionException { StatusCode: { } rejected })
                return new(ModelFailureKind.KiloRejection, (int)rejected);
            if (error is HttpRequestException { StatusCode: { } status })
                return new(ModelFailureKind.Http, (int)status);
            if (error is System.ClientModel.ClientResultException client)
                return client.Status == 0 ? new(ModelFailureKind.Transport) : new(ModelFailureKind.Http, client.Status);
            if (error is TimeoutException or OperationCanceledException) return new(ModelFailureKind.Timeout);
            if (error is IOException or HttpRequestException or System.Net.Sockets.SocketException)
                return new(ModelFailureKind.Transport);
            if (error is IncompleteResponseException) return new(ModelFailureKind.Incomplete);
        }
        return new(ModelFailureKind.Permanent);
    }

    private async Task ModelAsync(Frame frame, CancellationToken stop)
    {
        var call = frame.Read<ModelCall>();
        using var client = call.Route switch
        {
            "main" when Request.Model is { } model => owner.Engine.ModelClient?.Invoke() ?? ChatClientFactory.CreateChatClient(model, Request.SessionId,
                Request.ModelCapabilities == null ? null : ModelCapabilityRegistry.ResolveEffective(Request.ModelOptions, Request.ModelCapabilities)),
            "approval" => Request.CreateApprovalClient?.Invoke(),
            "compact" => Request.CreateCompactionClient?.Invoke(),
            "vision" => Request.Vision?.Create(),
            _ => null
        } ?? throw new InvalidOperationException();
        var options = new ChatOptions { Instructions = call.Instructions, MaxOutputTokens = call.MaxTokens, Reasoning = call.Reasoning,
            Tools = call.Tools.Select(tool => (AITool)AIFunctionFactory.CreateDeclaration(tool.Name, tool.Description, tool.Schema)).ToList() };
        if (call.Effort != null) (options.AdditionalProperties ??= [])["reasoning_effort"] = call.Effort;
        if (call.Tier != null) (options.AdditionalProperties ??= [])["service_tier"] = call.Tier;
        await foreach (var update in client.GetStreamingResponseAsync(call.Messages, options, stop).ConfigureAwait(false))
        {
            update.RawRepresentation = null;
            await pipe.SendAsync(worker, Epoch, "Update", update, frame.Id, stop).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        foreach (var key in _leases.Keys)
            if (_leases.TryRemove(key, out var lease)) lease.Dispose();
        _stop.Dispose();
    }
}
