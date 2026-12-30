using Keen.Game2.Game.EntityComponents;
using Keen.Game2.Simulation.WorldObjects.FloatingObjects;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Model;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Components.Models;
using Keen.VRage.Library.Extensions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Components;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private sealed record Drop(long Id,FloatingObjectComponent Stack);
    private static long nextFloatingId=1L<<59;
    private readonly Dictionary<Entity,Drop> looseItems=new(ReferenceEqualityComparer.Instance);

    private void OpenFloatingObjects()
    {
        FloatingObjectAccess.Current.Clear();
        foreach(var entity in Session.Entities) TrackFloatingObject(entity);
    }

    private void CloseFloatingObjects()
    {
        looseItems.Clear();
        FloatingObjectAccess.Current.Clear();
    }

    private long? FloatingObjectId(Entity entity)=>looseItems.GetValueOrDefault(entity)?.Id;

    private static void PublishDrop(FloatingObjectChange? change)
    {
        if(change!=null) ModManager.Dispatch(context=>context.Publish(change));
    }

    private void TrackFloatingObject(Entity entity)
    {
        if(closed) return;
        try
        {
            if(entity.TryGet<FloatingObjectComponent>() is not { } drop || looseItems.ContainsKey(entity)) return;
            var entry=new Drop(Interlocked.Increment(ref nextFloatingId),drop);
            looseItems.Add(entity,entry);
            ReadFloatingObject(entity,entry);
        }
        catch(Exception ex) { Report(ex); }
    }

    private void ForgetFloatingObject(Entity entity)
    {
        if(looseItems.Remove(entity,out var drop)) PublishDrop(FloatingObjectAccess.Remove(drop.Id));
    }

    private void SampleFloatingObjects()
    {
        if(closed || looseItems.Count==0) return;
        // Dispatch can run mod code. Snapshot the collection before delivering any notifications.
        foreach(var (entity,drop) in looseItems.ToArray())
        {
            if(closed || looseItems.GetValueOrDefault(entity)!=drop) continue;
            try { ReadFloatingObject(entity,drop); }
            catch(Exception ex) { Report(ex); }
        }
    }

    private void ReadFloatingObject(Entity entity,Drop drop)
    {
        var stack=drop.Stack;
        var amount=(decimal)stack.Amount;
        if(amount<=0 || stack.ItemType is not { } item)
        {
            PublishDrop(FloatingObjectAccess.Remove(drop.Id));
            return;
        }
        if(entity.TryGet<WorldTransformComponent>() is not { } transform) return;
        var world=WeaponMatrix((MatrixD)transform.WorldTransform);
        var contents=new InventoryItemSnapshot(1,item.Guid,item.DebugNameShort ?? item.Guid.ToString("N"),
            item.DisplayName.ToString(),item.Type.ToString(),amount,(decimal)item.MassPerUnit)
            { ContainerFillRatio=InventoryReader.ContainerFillRatio(stack.MetaData) };
        var motion=entity.TryGet<RigidBodyComponent>()?.CurrentMotionType ??
            entity.TryGet<ModelPhysicsEntityComponent>()?.Motion;
        var body=motion.HasValue ? gridBodies.Read(Session.SessionComponents,entity,motion.Value) : null;
        WorldPoint? min=null,max=null;
        try
        {
            if(entity.TryGet<ModelComponent>() is { } model &&
                model.Model.TryGetMetadata(out AssetModelMetadata metadata))
            {
                var box=metadata.BoundingBox;
                min=new(box.Min.X,box.Min.Y,box.Min.Z);
                max=new(box.Max.X,box.Max.Y,box.Max.Z);
            }
        }
        catch(Exception ex) { Report(ex); }
        PublishDrop(FloatingObjectAccess.Update(new(drop.Id,contents,world,stack.PickupBlocked,body,min,max)));
    }
}
