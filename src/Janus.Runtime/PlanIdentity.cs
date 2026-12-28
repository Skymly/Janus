using System.Text.Json;

namespace Janus.Runtime;

public sealed partial class WorkspaceTools
{
    private readonly HashSet<string> _retired=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,PlanStepState> _removed=new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _publishing=new(1,1);
    private string Revision => CheckResult.ProbeId(_request.TurnId,
        JsonSerializer.Serialize(new { title=_taskBoardTitle,steps=_taskBoard,retired=_retired }))[..16];
    private string Conflict(string reason)
    {
        _toolOutcome=ToolOutcome.Failed;
        return reason+$" Use explicit ID | label | status. valid IDs: {string.Join(", ",_taskBoard.Take(16).Select(s=>s.Id))}. revision={Revision}";
    }

    private static bool TaskId(string? value)=>value is { Length:>0 and <=128 } &&
        !value.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c)||c=='|');

    public async Task<string> UpdatePlanAsync(string title,string? steps=null,string? expectedRevision=null)
    {
        var implicitIds=new HashSet<int>();
        var implicitStates=new HashSet<int>();
        var parsed=steps==null ? null : ParsePlanSteps(steps,implicitIds,implicitStates);
        var resolvedTitle=string.IsNullOrWhiteSpace(title) ? "Plan" : title.Trim();
        List<PlanStepState> next=[];
        string[] removed;
        string reply;
        lock (_taskBoardLock)
        {
            if (expectedRevision!=null && expectedRevision!=Revision) return Conflict("Stale plan.");
            if (parsed is { Count:0 }) return Conflict("Empty replacement.");
            if (_taskBoard.DistinctBy(x=>x.Id,StringComparer.OrdinalIgnoreCase).Count()!=_taskBoard.Count)
                return Conflict("Ambiguous legacy IDs.");
            var old=_taskBoard.ToDictionary(s=>s.Id,StringComparer.OrdinalIgnoreCase);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (parsed==null) next.AddRange(_taskBoard);
            else for (int i=0;i<parsed.Count;i++)
            {
                var row=parsed[i];
                if (implicitIds.Contains(i))
                {
                    var matches=_taskBoard.Where(s=>s.Label==row.Label).ToArray();
                    if (matches.Length>1 || parsed.Count(s=>s.Label==row.Label)>1) return Conflict("Ambiguous label.");
                    var id=matches.FirstOrDefault()?.Id;
                    if (id==null)
                    {
                        int n=i+1;
                        do { id="s"+n++; } while (old.ContainsKey(id) || _retired.Contains(id) || seen.Contains(id));
                    }
                    row=row with { Id=id };
                }
                if (!TaskId(row.Id) || row.Label.Length==0 || !seen.Add(row.Id) || _retired.Contains(row.Id))
                    return Conflict("Duplicate, retired or invalid task ID.");
                if (old.TryGetValue(row.Id,out var previous))
                {
                    if (previous.Id!=row.Id) return Conflict("ID casing conflict.");
                    row=previous with { Label=row.Label,Status=implicitStates.Contains(i)?previous.Status:row.Status };
                }
                next.Add(row);
            }
            if (_taskBoardTitle==resolvedTitle && next.Count==_taskBoard.Count &&
                _taskBoard.Zip(next).All(pair=>SameTask(pair.First,pair.Second))) return "Plan unchanged.";
            removed=old.Keys.Except(next.Select(s=>s.Id),StringComparer.OrdinalIgnoreCase).ToArray();
            if (next.Any(s=>s.BlockedBy?.Intersect(removed,StringComparer.OrdinalIgnoreCase).Any()==true))
                return Conflict("Replacement would orphan a dependency.");
            RememberOpenScope();
            foreach (var id in removed) _removed[id]=old[id];
            _retired.UnionWith(removed);
            _taskBoardTitle=resolvedTitle;
            _lastUpdatedTask=null;
            _taskBoard.Clear();
            _taskBoard.AddRange(next);
            reply=JsonSerializer.Serialize(new { revision=Revision,retired=removed,
                kept=next.Where(s=>old.ContainsKey(s.Id)).Select(s=>s.Id),
                added=next.Where(s=>!old.ContainsKey(s.Id)).Select(s=>s.Id),
                renamed=next.Where(s=>old.TryGetValue(s.Id,out var prev) && prev.Label!=s.Label)
                    .Select(s=>new { s.Id,previous=old[s.Id].Label,s.Label }) });
        }
        if (removed.Length>0)
            await EmitToolCallAsync(new(_request.SessionId,_request.TurnId,NewOperation()+":retired","janus.plan",
                "Retired",JsonSerializer.Serialize(removed),CommandExecutionStatus.Completed,"失效任务 ID · "+string.Join(", ",removed)),settles:false);
        await EmitTaskBoardAsync(resolvedTitle,next);
        return reply;
    }
}
