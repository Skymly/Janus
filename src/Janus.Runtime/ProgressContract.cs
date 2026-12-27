namespace Janus.Runtime;

// Also embedded into the disposable desktop check. The supplied progress must
// count completed work, never the number of times the observer polled.
public sealed record ProgressContract(string Case,string End,int MaxIdle=2,int MinSamples=2,int MaxSamples=128)
{
    internal bool Valid => End is "done" or "cancelled" or "closed" or "running" or "heartbeat" &&
        MaxIdle is >=0 and <=4096 && MinSamples>=2 && MinSamples<=MaxSamples && MaxSamples<=4096;

    internal (bool? Pass,int Deviation) Evaluate(IEnumerable<string> lines)
    {
        int index=0,idle=0,terminal=0;
        long? previous=null;
        string last="";
        bool advanced=false;
        foreach (string line in lines)
        {
            if (++index>MaxSamples) return (null,0);
            var fields=line.Split(' ');
            if (fields.Length!=2 || !long.TryParse(fields[1],out var value) || value<0 ||
                fields[0] is not ("running" or "paused" or "done" or "closed" or "cancelled" or "heartbeat"))
                return (null,0);
            string phase=fields[0];
            bool ended=phase is "done" or "cancelled" or "closed";
            if (value<previous || terminal>0 && (phase!=last || value!=previous) ||
                phase=="paused" && previous.HasValue && value!=previous ||
                ended && phase!=End) return (false,index);
            if (ended) terminal++;
            if (phase=="running" && previous==value)
            {
                if (++idle>MaxIdle) return (false,index);
            }
            else idle=0;
            advanced |= value>previous;
            previous=value;
            last=phase;
        }
        if (index<MinSamples || last!=End || (terminal>0 && terminal<2) ||
            (End is "done" or "running" && !advanced)) return (null,0);
        return (true,0);
    }
}
