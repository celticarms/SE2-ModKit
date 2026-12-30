using System.Collections.Immutable;

namespace SE2ML;

/// <summary>GUID-keyed text for one entity, mod and world. Handles expire when the entity or world closes.</summary>
public sealed class EntityStorage
{
    private readonly object gate=new();
    private readonly CancellationToken lifetime;
    private readonly Func<bool> alive;
    private readonly Func<string?> location;
    private readonly ModContext owner;
    private ImmutableDictionary<Guid,string>? data;
    private string? key;
    private bool resolved;
    private long detachments;
    /// <summary>Changes when the component is removed, even if it has since been reattached.</summary>
    public long Detachments { get { lock(gate) return detachments; } }
    private bool changedBeforeSave;
    private readonly HashSet<Guid> removed=[];
    private bool replaceOnSave;

    internal EntityStorage(ModContext owner,CancellationToken lifetime,Func<bool> alive,Func<string?> location)
    {
        this.owner=owner;
        this.lifetime=lifetime;
        this.alive=alive;
        this.location=location;
    }
    private void Check()
    {
        lifetime.ThrowIfCancellationRequested();
        if(owner.JobStopping!=lifetime || !alive())
            throw new InvalidOperationException("The entity has left this world.");
    }
    // Saves can acquire a storage ID after WorldLoaded. Merge only explicitly edited keys on late attachment.
    internal void Open()
    {
        lock(gate)
        {
            Check();
            if(resolved || string.IsNullOrWhiteSpace(owner.World?.StorageId) || owner.Host==null) return;
            var path=location();
            if(path!=null)
            {
                var saved=replaceOnSave ? null : owner.Settings.Read<ImmutableDictionary<Guid,string>?>(path,null);
                if(saved?.Values.Any(x=>x==null)==true) throw new InvalidDataException("Invalid entity storage.");
                var next=changedBeforeSave
                    ? data==null ? null : (saved ?? ImmutableDictionary<Guid,string>.Empty).SetItems(data).RemoveRange(removed)
                    : saved;
                if(changedBeforeSave) Write(path,next);
                data=next;
                key=path;
            }
            removed.Clear();
            resolved=true;
        }
    }
    private void Write(string path,ImmutableDictionary<Guid,string>? next)
    {
        Check();
        if(path!=location()) throw new InvalidOperationException("Entity storage location changed or became ambiguous.");
        if(next==null) owner.Settings.Remove(path);
        else owner.Settings.Write(path,next);
    }
    private void Commit(ImmutableDictionary<Guid,string>? next)
    {
        if(key!=null) Write(key,next);
        if(!resolved) changedBeforeSave=true;
        data=next;
    }
    public bool IsPersistent { get { lock(gate) { Open(); return key!=null; } } }
    public bool IsAttached { get { lock(gate) { Open(); return data!=null; } } }
    public ImmutableDictionary<Guid,string> Snapshot
    {
        get { lock(gate) { Open(); return data ?? ImmutableDictionary<Guid,string>.Empty; } }
    }
    public bool TryGetValue(Guid id,out string? value) => Snapshot.TryGetValue(id,out value);

    public void SetValue(Guid id,string value,bool overwrite=true)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock(gate)
        {
            var now=Snapshot;
            if(!overwrite && now.ContainsKey(id)) throw new ArgumentException("Duplicate storage key.",nameof(id));
            Commit(now.SetItem(id,value));
            removed.Remove(id);
        }
    }
    public bool RemoveValue(Guid id,string? expected=null)
    {
        lock(gate)
        {
            var now=Snapshot;
            if(!now.TryGetValue(id,out var value) || (expected!=null && expected!=value)) return false;
            Commit(now.Remove(id));
            if(!resolved) removed.Add(id);
            return true;
        }
    }
    /// <summary>Attach a new component without discarding unedited keys if the save ID arrives later.</summary>
    public void Attach(IEnumerable<KeyValuePair<Guid,string>> entries)
    {
        var initial=entries.ToImmutableDictionary();
        if(initial.Values.Any(x=>x==null)) throw new ArgumentException("Storage values must be strings.",nameof(entries));
        lock(gate)
        {
            Open();
            if(data!=null) throw new InvalidOperationException("Entity already has a storage component.");
            Commit(initial);
        }
    }
    /// <summary>Replace this mod's entire component. Null detaches it.</summary>
    public void Replace(IEnumerable<KeyValuePair<Guid,string>>? entries)
    {
        var next=entries?.ToImmutableDictionary();
        if(next?.Values.Any(x=>x==null)==true) throw new ArgumentException("Storage values must be strings.",nameof(entries));
        lock(gate)
        {
            Open();
            Commit(next);
            if(next==null) detachments++;
            replaceOnSave=true;
            removed.Clear();
        }
    }
}

public sealed partial class ModContext
{
    /// <summary>Pass an entity ID, including the negative GridInfo.EntityId for a grid.</summary>
    public EntityStorage? GetEntityStorage(long entityId)
    {
        var scope=session;
        if(scope==null || scope.Token!=JobStopping || scope.Token.IsCancellationRequested) return null;
        if(scope.Entities.TryGetValue(entityId,out var found))
        {
            if(found.Available()) return found.Store;
            scope.Entities.TryRemove(entityId,out _);
        }
        if(DescribeStorage(entityId,scope.Token) is not { } binding) return null;
        return scope.Entities.GetOrAdd(entityId,binding).Store;
    }

    private sealed record StorageBinding(EntityStorage Store,Func<bool> Available);
    private StorageBinding? DescribeStorage(long id,CancellationToken token)
    {
        StorageBinding Create(Func<bool> alive,Func<string?> location) => new(new(this,token,alive,location),alive);
        var entity=GetEntity(id);
        if(entity?.Planet is { } planet)
            return Create(()=>Planets.Any(p=>p.EntityId==id && p.Id==planet.Id),
                ()=>planet.Id!=Guid.Empty && Planets.Count(p=>p.Id==planet.Id)==1 ? $"entity.planet.{planet.Id:N}" : null);
        if(entity?.Character is { } body)
            return Create(()=>Character?.EntityId==body.EntityId,()=>null);
        bool UniqueName(long gridId,string? name,BlockInfo[] blocks) =>
            !string.IsNullOrWhiteSpace(name) &&
            (GetGrid(gridId)?.Name ?? blocks.FirstOrDefault(b=>b.GridId==gridId)?.GridName)==name &&
            !EntityAccess.Grids.Values.Any(g=>g.Id!=gridId && g.Name==name) &&
            !blocks.Any(b=>b.GridId!=gridId && b.GridName==name && GetGrid(b.GridId)==null);

        if(entity?.Block is { } block)
        {
            var name=GetGrid(block.GridId)?.Name ?? block.GridName;
            var min=block.Properties?.Min;
            return Create(()=>GetBlock(id) is { } current && current.GridId==block.GridId &&
                current.DefinitionId==block.DefinitionId && current.Properties?.Min==min,()=>
            {
                var blocks=GetBlocks();
                if(name==null || min is not { } cell || !UniqueName(block.GridId,name,blocks) ||
                    blocks.Any(b=>b.GridId==block.GridId && b.Id!=id && b.Properties?.Min==cell &&
                        b.DefinitionId==block.DefinitionId)) return null;
                return FormattableString.Invariant($"entity.block.{name.Length}:{name}|{cell.X},{cell.Y},{cell.Z}|{block.DefinitionId:N}");
            });
        }
        if(entity is { IsGrid:true } grid)
        {
            string? name=grid.Grid?.Name ?? GetBlocks().FirstOrDefault(b=>b.GridId==grid.GridId)?.GridName;
            return Create(()=>GetGrid(grid.GridId)!=null || GetBlocks().Any(b=>b.GridId==grid.GridId),()=>
            {
                if(!UniqueName(grid.GridId,name,GetBlocks())) return null;
                return "entity.grid."+name;
            });
        }
        if(VoxelMaps.Any(m=>m.Id==id)) return Create(()=>VoxelMaps.Any(m=>m.Id==id),()=>null);
        return null;
    }
}
