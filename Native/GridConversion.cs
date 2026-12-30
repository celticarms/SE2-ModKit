using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Permissions;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private async Task<bool> ConvertGrid(long id,bool expected,bool isStatic,long player,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=player || !entityGrids.TryGetValue(id,out var entry) ||
            entry.Grid.GridClosing || entry.Grid.CubeBlockStorage.CubeBlockCount<=0 ||
            entry.Physics is not { } motion ||
            motion.GridMotionType!=(expected ? BodyArgs.Motion.Static : BodyArgs.Motion.Dynamic)) return false;
        var entity=entry.Grid.Entity;
        var viewer=LocalIdentity();
        var owner=entity.TryGet<OwnershipComponent>()?.Owner ??
            Session.SessionComponents.TryGet<OwnershipSessionComponent>()?.TryGetOwnerOf(entity) ?? default;
        if(!viewer.IsValid() || (long)viewer!=player || owner!=viewer ||
            Session.SessionComponents.TryGet<PermissionsSessionComponent>()?.CanPlaceBlock(entity,viewer)!=true ||
            Session.SessionComponents.Components.OfType<IPhysics>().FirstOrDefault()?.HasBody(entity.Data)!=true)
            return false;
        if(expected==isStatic) return true;

        // Making a body static discards its velocities. Only do this at rest.
        if(isStatic && (!entity.Data.TryGet(out RigidBodyData body) ||
            body.LinearVelocity!=Vector3.Zero || body.AngularVelocity!=Vector3.Zero)) return false;
        if(!GridConversion.AllowsTerrain(isStatic,GridsNeedSupport,TouchesTerrain(entry.Grid))) return false;
        token.ThrowIfCancellationRequested();
        motion.SetGridMotion(isStatic);
        SampleGrid(id,entry);
        // Leave LastStatic alone. PublishGridChanges delivers the regular sampled event.
        return motion.GridMotionType==(isStatic ? BodyArgs.Motion.Static : BodyArgs.Motion.Dynamic);
    }

    private bool TouchesTerrain(CubeGridComponent grid)
    {
        // Conservative whole-grid box. A station wrapped around a rock is also held
        // until the rock clears the box. Test content, not the entire planet volume.
        var cells=grid.CubeBlockStorage.Boundary;
        var half=new Vector3(.125f);
        var box=new BoundingBox((Vector3)cells.Min*.25f-half,(Vector3)cells.Max*.25f+half);
        var world=grid.GetWorldTransform(Vector3I.Zero);
        foreach(var (map,_) in voxelSources.Values)
            if(!map.Lifetime.IsInvalidOrExpired && map.Storage is { Closed:false,MarkedForClose:false } &&
                map.Intersect(box,in world)!=ContainmentType.Disjoint) return true;
        return false;
    }
}
