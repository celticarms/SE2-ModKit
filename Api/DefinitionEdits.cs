namespace SE2ML;

// One registry for each world and kind of definition. Only the owning engine thread
// consumes changes. Cancellation cannot call the engine from an unloading mod.
internal sealed class DefinitionEdits
{
    private readonly Dictionary<CancellationToken,Dictionary<Guid,(long Order,float Value)>> owners=[];
    private readonly HashSet<Guid> dirty=[];
    private readonly HashSet<Guid> blocked=[];
    private long serial;
    private bool closed;

    internal bool Request(CancellationToken owner,Guid key,float? value)
    {
        lock(owners)
        {
            if(closed || owner.IsCancellationRequested || key==Guid.Empty || blocked.Contains(key)) return false;
            if(value==null)
            {
                if(owners.TryGetValue(owner,out var items) && items.Remove(key))
                {
                    dirty.Add(key);
                    if(items.Count==0) owners.Remove(owner);
                }
                return true;
            }
            if(!float.IsFinite(value.Value) || value<=0) return false;
            if(!owners.TryGetValue(owner,out var layer)) owners.Add(owner,layer=[]);
            layer[key]=(++serial,value.Value);
            dirty.Add(key);
            return true;
        }
    }

    internal float? Read(Guid key)
    {
        lock(owners)
        {
            long newest=0;
            float? result=null;
            foreach(var (owner,items) in owners)
                if(!owner.IsCancellationRequested && items.TryGetValue(key,out var item) && item.Order>newest)
                    (newest,result)=item;
            return result;
        }
    }

    internal (Guid Id,float? Value)[] TakeChanges()
    {
        lock(owners)
        {
            if(owners.Count!=0)
            {
                foreach(var owner in owners.Keys.Where(t=>t.IsCancellationRequested).ToArray())
                {
                    dirty.UnionWith(owners[owner].Keys);
                    owners.Remove(owner);
                }
            }
            if(dirty.Count==0) return [];
            var result=dirty.Select(id=>(id,Read(id))).ToArray();
            dirty.Clear();
            return result;
        }
    }

    // Another writer changed the native value. Do not reassert an old request over it.
    internal void Reject(Guid key)
    {
        lock(owners)
        {
            blocked.Add(key);
            dirty.Remove(key);
            foreach(var items in owners.Values) items.Remove(key);
        }
    }

    internal void Close()
    {
        lock(owners)
        {
            closed=true;
            owners.Clear();
            dirty.Clear();
        }
    }
}

// Compare the live definition with our last confirmed write before changing or restoring it.
internal sealed class DefinitionValue<T>(T definition,Func<T,float> read,Action<T,float> write) where T:class
{
    internal T Target { get; }=definition;
    internal float Original { get; }=read(definition);
    private float expected=read(definition);

    internal bool Apply(float? request)
    {
        float current=read(Target);
        if(current!=expected) return false;
        float value=request ?? Original;
        if(value==current) return true;
        if(!float.IsFinite(value) || value<=0) return false;
        write(Target,value);
        if(read(Target)!=value) return false;
        expected=value;
        return true;
    }
}

public sealed partial record SessionInfo
{
    internal DefinitionEdits? MassEdits { get; init; }
    internal DefinitionEdits? PlacementEdits { get; init; }
}

public sealed partial class ModContext
{
    /// <summary>Requested kilograms per block, falling back to the last confirmed catalog value.</summary>
    public float? GetBlockMass(Guid definitionId)=>JobStopping.IsCancellationRequested ? null :
        Session?.MassEdits?.Read(definitionId) ?? BlockDefinitions.GetValueOrDefault(definitionId)?.Mass;

    /// <summary>Queue a local mass change for every block with this definition. Null releases this mod's request.</summary>
    public bool TrySetBlockMass(Guid definitionId,float? kilograms)
    {
        var owner=JobStopping;
        if(owner.IsCancellationRequested ||
            Session is not { IsServer:true,IsDedicated:false,LocalOnly:true,MassEdits:{ } edits } ||
            !BlockDefinitions.TryGetValue(definitionId,out var definition) || !(definition.Mass>0) ||
            kilograms is <=0 or >1_000_000_000) return false;
        return edits.Request(owner,definitionId,kilograms);
    }

    /// <summary>Base minimum in metres. SE2 increases the actual distance for large or rotated previews.</summary>
    public float? MinimumBuildDistance=>JobStopping.IsCancellationRequested || CubeBuilder is not { } tool ?
        null : (tool.ToolId is Guid id ? Session?.PlacementEdits?.Read(id) : null) ?? tool.MinDistance;

    /// <summary>Queue an active local tool definition edit, or pass null to release it.</summary>
    public bool TrySetMinimumBuildDistance(float? metres)
    {
        var owner=JobStopping;
        if(owner.IsCancellationRequested ||
            Session is not { IsServer:true,IsDedicated:false,LocalOnly:true,LocalPlayerId:long viewer,
                PlacementEdits:{ } edits,CubeBuilder:{ Active:true,ToolId:Guid id,MinDistance:not null,
                    MaxDistance:float maximum } tool } || viewer==0 ||
            (metres.HasValue && (!tool.CreatingBlock || metres<.1f || !(metres<=maximum)))) return false;
        return edits.Request(owner,id,metres);
    }
}
