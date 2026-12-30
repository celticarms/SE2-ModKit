namespace SE2ML;

public sealed partial class ModContext
{
    /// <summary>Request visible or hidden armor edges for a definition. Null releases this
    /// mod's request. The SE2 renderer only supports a uniform setting across all armor.</summary>
    public bool TrySetArmorEdges(Guid definitionId,bool? visible)
    {
        var token=JobStopping;
        if(token.IsCancellationRequested || Session is not { IsDedicated:false } ||
            ClientAccess.ArmorEdges is not { } edges || !edges.Contains(definitionId)) return false;
        return edges.Set(token,definitionId,visible);
    }

    /// <summary>Per-mod definition value, then a uniform request, then the client preference.
    /// Null if this is not an armor definition or no value is available.</summary>
    public bool? GetArmorEdges(Guid definitionId)
    {
        var token=JobStopping;
        if(token.IsCancellationRequested || Session is not { IsDedicated:false } session ||
            ClientAccess.ArmorEdges is not { } edges || !edges.Contains(definitionId)) return null;
        return edges.Get(token,definitionId) ?? session.Configuration.ArmorBevel;
    }
}

// Each game catalog has its own owners. Do not turn one edited block, a mixture of values,
// or edits pooled across different mods into an unintended scene-wide rendering change.
internal sealed class ArmorEdgeRequests(IEnumerable<BlockDefinitionInfo> catalog)
{
    private readonly Dictionary<CancellationToken,Dictionary<Guid,bool>> requests=[];
    private readonly HashSet<Guid> armor=catalog.Where(b=>b.Geometry?.Topology==CubeTopology.Armor)
        .Select(b=>b.Id).ToHashSet();
    private bool? uniform;
    internal bool Contains(Guid id)=>id!=Guid.Empty && armor.Contains(id);
    internal bool? Uniform { get { lock(requests) return uniform; } }

    internal bool? Get(CancellationToken owner,Guid id)
    {
        lock(requests) return requests.TryGetValue(owner,out var edits) && edits.TryGetValue(id,out bool value)
            ? value : uniform;
    }

    internal bool Set(CancellationToken owner,Guid id,bool? visible)
    {
        lock(requests)
        {
            if(owner.IsCancellationRequested) return false;
            if(!requests.TryGetValue(owner,out var edits))
            {
                if(!visible.HasValue) return true;
                requests.Add(owner,edits=[]);
                owner.UnsafeRegister(static (state,token)=>((ArmorEdgeRequests)state!).Release(token),this);
                if(owner.IsCancellationRequested) return false;
            }
            if(visible is bool value) edits[id]=value;
            else edits.Remove(id);
            Resolve();
            return true;
        }
    }
    private void Release(CancellationToken token)
    {
        lock(requests) if(requests.Remove(token)) Resolve();
    }
    private void Resolve()
    {
        uniform=null;
        foreach(var edits in requests.Values)
        {
            if(edits.Count!=armor.Count || armor.Count==0) continue;
            if(edits.Values.All(v=>!v)) { uniform=false; return; }
            if(edits.Values.All(v=>v)) uniform=true;
        }
    }
}

// Only write a shader override while needed. Treat a graphics settings refresh as an
// invalidation. Always restore the latest player preference, even if it changed mid-world.
internal sealed class ArmorEdgeOutput
{
    private bool? applied;
    internal bool Active=>applied.HasValue;
    internal void Update(bool? request,bool preference,bool refresh,Action<bool> write)
    {
        if(request.HasValue && request!=preference)
        {
            if(refresh || applied!=request) write(request.Value);
            applied=request;
        }
        else if(applied.HasValue)
        {
            if(applied!=preference) write(preference);
            applied=null;
        }
    }
}
