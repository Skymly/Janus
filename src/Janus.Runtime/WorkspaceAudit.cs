namespace Janus.Runtime;

internal sealed record DiskEntry(string Path,string State,string? Edited,string? Current,bool ThisTurn);
internal sealed record WorkspaceAudit(bool Known,bool Partial,int Net,int Edited,DiskEntry[] Entries)
{
    internal string Summary => !Known ? "工作区核对 · 起点未知或采样未完成，无法确认净差异。" :
        $"工作区核对 · 首轮以来净变化 {Net} 项 · 本轮专用编辑 {Edited} 个路径 · 来源未归因"+
        (Partial ? " · 部分核对" : "") + string.Concat(Entries.OrderBy(e=>e.State=="与末次编辑一致").Take(12)
            .Select(e=>$"\n{e.Path} · {e.State}"))+(Entries.Length>12 ? "\n其余见变更与轨迹。" : "");
}
