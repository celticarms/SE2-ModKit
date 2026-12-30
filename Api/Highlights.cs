using System.Collections.Concurrent;

namespace SE2ML;

/// <summary>Client-local model outline. A zero period is steady. Color includes alpha.</summary>
public sealed record LocalHighlight(HudColor Color,float PulseSeconds=0);

public sealed partial class ModContext
{
    /// <summary>Queue highlights on a block, its named model child or a snapshot of a grid's blocks.
    /// Grid entity IDs are negative. Pass null to withdraw this owner's request.</summary>
    public bool TrySetHighlight(long entityId,LocalHighlight? style)
    {
        var token=JobStopping;
        if(entityId is 0 or long.MinValue || token.IsCancellationRequested ||
            Session is not { LocalOnly:true,IsServer:true,IsDedicated:false }) return false;
        if(style==null) { HighlightAccess.Remove(token,entityId); return true; }
        if(!float.IsFinite(style.PulseSeconds) || style.PulseSeconds<0)
            throw new ArgumentOutOfRangeException(nameof(style));
        if(entityId<0 && GetGrid(-entityId)!=null)
            return HighlightAccess.Set(token,entityId,style,GetBlocks().Where(b=>b.GridId==-entityId).Select(b=>b.Id));
        if(GetBlock(entityId)==null && !RenderAccess.IsSubpart(entityId)) return false;
        return HighlightAccess.Set(token,entityId,style,[entityId]);
    }
}

internal static class HighlightAccess
{
    private sealed record Request(long Version,LocalHighlight Style,(long Id,RenderAccess.Target Target)[] Members);
    private static long serial;
    private static readonly ConcurrentDictionary<(CancellationToken Owner,long Id),Request> requests=new();

    internal static bool Set(CancellationToken owner,long id,LocalHighlight style,IEnumerable<long> ids)
    {
        var members=new List<(long,RenderAccess.Target)>();
        foreach(long member in ids)
        {
            if(RenderAccess.Watch(member) is not { } target) return false;
            members.Add((member,target));
        }
        if(members.Count==0 || owner.IsCancellationRequested) return false;
        requests[(owner,id)]=new(Interlocked.Increment(ref serial),style,[..members]);
        return true;
    }

    internal static void Remove(CancellationToken owner,long id) => requests.TryRemove((owner,id),out _);
    internal static void Reset() => requests.Clear();

    // Resolve overlapping grid, block and mod requests without destroying older owners' effects.
    internal static void Collect(Dictionary<long,(long Version,LocalHighlight Style)> result)
    {
        result.Clear();
        if(requests.IsEmpty) return;
        long now=Environment.TickCount64;
        foreach(var pair in requests)
        {
            var request=pair.Value;
            bool active=false;
            if(!pair.Key.Owner.IsCancellationRequested)
                foreach(var (id,target) in request.Members)
                {
                    if(!ReferenceEquals(RenderAccess.Targets.GetValueOrDefault(id),target)) continue;
                    Interlocked.Exchange(ref target.LastRead,now);
                    active=true;
                    if(!result.TryGetValue(id,out var other) || other.Version<request.Version)
                        result[id]=(request.Version,request.Style);
                }
            if(!active) requests.TryRemove(pair);
        }
    }
}
