using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace SE2ML;

/// <summary>A loose SE2 item stack in the server scene. The ID lasts for one scene entity.
/// Bounds are local model coordinates and may be absent while the model is streaming.</summary>
public sealed record FloatingObjectInfo(long EntityId,InventoryItemSnapshot Item,CameraMatrix World,
    bool PickupBlocked,PhysicsInfo? Physics,WorldPoint? LocalMin,WorldPoint? LocalMax)
{
    public WorldPoint Position=>new(World.M41,World.M42,World.M43);
}

public sealed partial class ModContext
{
    public event Action<FloatingObjectInfo>? FloatingObjectAdded;
    /// <summary>A new stack, transform, pickup state or physics sample for an existing loose item.</summary>
    public event Action<FloatingObjectInfo>? FloatingObjectChanged;
    public event Action<FloatingObjectInfo>? FloatingObjectRemoved;

    public FloatingObjectInfo? GetFloatingObject(long entityId)=>
        WorldStopping.IsCancellationRequested ? null : FloatingObjectAccess.Current.GetValueOrDefault(entityId);

    public ImmutableArray<FloatingObjectInfo> GetFloatingObjects()=>
        WorldStopping.IsCancellationRequested ? [] : [..FloatingObjectAccess.Current.Values];

    internal void Publish(FloatingObjectChange change)
    {
        if(WorldStopping.IsCancellationRequested || Stopping.IsCancellationRequested) return;
        NotifyEach(change.Before==null ? FloatingObjectAdded : change.After==null ? FloatingObjectRemoved :
            FloatingObjectChanged,change.After ?? change.Before!,"Floating object");
    }
}

internal sealed record FloatingObjectChange(FloatingObjectInfo? Before,FloatingObjectInfo? After);

internal static class FloatingObjectAccess
{
    // One server-scene writer. Readers never retain references to native item stacks or entities.
    internal static readonly ConcurrentDictionary<long,FloatingObjectInfo> Current=new();
    internal static FloatingObjectChange? Update(FloatingObjectInfo value)
    {
        if(value.Item.Amount<=0) return Remove(value.EntityId);
        var old=Current.GetValueOrDefault(value.EntityId);
        if(old==value) return null;
        Current[value.EntityId]=value;
        return new(old,value);
    }

    internal static FloatingObjectChange? Remove(long id)=>
        Current.TryRemove(id,out var value) ? new(value,null) : null;
}
