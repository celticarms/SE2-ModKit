using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Multiplayer.Replications.FailureStrategies;
using Keen.VRage.Physics.Definitions;
using Visuals=Keen.Game2.Simulation.GameSystems.ProjectileSystems.ProjectileVisualsServerSessionComponent;

namespace SE2ML.Native;

public sealed partial class ClientObserver
{
    // Subscribe on the client session entity. Never replace the projectile simulator or mutate game hits.
    private const int ProjectileBudget=1024;
    private readonly List<ProjectileTrace> traces=[];
    private readonly List<ProjectileImpact> impacts=[];
    private bool watchingTraces,watchingImpacts,projectileWarning;

    private void ProjectileWarning(Exception ex)
    {
        if(projectileWarning) return;
        projectileWarning=true;
        LoaderRuntime.Log($"Projectile observations unavailable or incomplete: {ex.Message}");
    }

    private void OpenProjectiles()
    {
        try
        {
            Visuals.RequestCreateTracerEffectSignal.Subscribe(Session.SessionComponents,Trace);
            watchingTraces=true;
            Visuals.RequestCreateImpactEffectSignal.Subscribe(Session.SessionComponents,Impact);
            watchingImpacts=true;
        }
        catch(Exception ex) { ProjectileWarning(ex); }
    }

    private void CloseProjectiles()
    {
        try { if(watchingTraces) Visuals.RequestCreateTracerEffectSignal.Unsubscribe(Session.SessionComponents,Trace); }
        catch(Exception ex) { ProjectileWarning(ex); }
        try { if(watchingImpacts) Visuals.RequestCreateImpactEffectSignal.Unsubscribe(Session.SessionComponents,Impact); }
        catch(Exception ex) { ProjectileWarning(ex); }
        watchingTraces=watchingImpacts=false;
        pendingMissiles=null;
        pendingHits.Clear();
        traces.Clear();
        impacts.Clear();
    }

    private void FlushProjectiles()
    {
        if(traces.Count==0 && impacts.Count==0) { FlushMissiles(null); return; }
        var frame=new ProjectileFrame(traces,impacts);
        traces.Clear();
        impacts.Clear();
        if(!closed) ModManager.Dispatch(context=>context.Publish(frame));
        FlushMissiles(frame);
    }

    // Client and server entities differ. Resolve only unique grid matches, then confirm
    // the occupied cell against the existing server-side spatial index.
    private long? ObservedEntity(Entity? entity)
    {
        if(entity==null) return null;
        if(bodies.TryGetValue(entity,out var identity)) return identity.Id;
        var block=Part<CubeBlockComponent>(entity);
        var grid=block?.Grid ?? Part<CubeGridComponent>(entity);
        if(grid==null) return null;
        var origin=grid.GetWorldTransform(Vector3I.Zero).Position;
        var name=grid.DisplayName.ToString();
        GridInfo? matching=null;
        foreach(var pair in EntityAccess.Grids)
        {
            var candidate=pair.Value;
            if(candidate.Name!=name || candidate.BlockCount!=grid.CubeBlockStorage.CubeBlockCount) continue;
            var p=candidate.Origin;
            if((origin-new Vector3D(p.X,p.Y,p.Z)).LengthSquared()>4) continue;
            if(matching!=null) return null;
            matching=candidate;
        }
        if(matching==null || block==null) return matching?.EntityId;
        foreach(var group in block.GetTransformedOccupiedCellGroups())
        {
            var cell=group.Min;
            var from=matching.CellToWorld(cell.X,cell.Y,cell.Z);
            var to=matching.CellToWorld(cell.X+.01,cell.Y,cell.Z);
            var hit=RayIndex.Cast(from,to,matching.Id,null);
            if(hit!=null) return hit.BlockId;
        }
        return matching.EntityId;
    }

    private static WorldPoint Sample(Vector3D value)=>new(value.X,value.Y,value.Z);

    private void Trace(Entity session,ProjectileDefinition projectile,SkipOnReplicationFail<Entity> source,
        Vector3 velocity,Vector3 relative,Vector3D delta,ProjectileVisualEffectOptions? options,
        bool enhanceVisibility,bool startsAtMuzzle)
    {
        if(closed || traces.Count>=ProjectileBudget || source.Value is not { } shooter) return;
        try
        {
            if(Part<WorldTransformComponent>(shooter) is not { } transform) return;
            var origin=WorldTransform.Transform((Vector3D)relative,transform.WorldTransform);
            var id=ObservedEntity(shooter);
            var ammo=id.HasValue ? DeviceAccess.Current.GetValueOrDefault(id.Value)?.Weapon?.LoadedProjectile : null;
            if(id!=null && ClientAccess.Current?.Session.Character?.EquippedTool is { } tool &&
                (id==tool.EntityId || id==tool.CharacterId)) ammo=tool.Gun?.LoadedProjectile;
            if(ammo?.Projectile!=projectile.Guid) ammo=BlockObserver.ObservedAmmo(projectile);
            traces.Add(new(traces.Count,ammo,id,Sample(origin),Sample(origin+delta),Sample(velocity),startsAtMuzzle));
        }
        catch(Exception ex) { ProjectileWarning(ex); }
    }

    private void Impact(Entity session,ProjectileDefinition projectile,PhysicsMaterialDefinition material,
        Vector3 direction,Vector3D position,Vector3 normal,SkipOnReplicationFail<Entity> target,
        WorldTransform transform,NullOnReplicationFail<Entity> block,HitResultFlags flags,ProjectileVisualEffectOptions? options)
    {
        if(closed || impacts.Count>=ProjectileBudget) return;
        try
        {
            long? id=ObservedEntity(block.Value) ?? ObservedEntity(target.Value);
            impacts.Add(new(projectile.Guid,id,Sample(position),Sample(direction),Sample(normal),material?.Guid,
                flags.HasFlag(HitResultFlags.Grid),flags.HasFlag(HitResultFlags.Critical),
                flags.HasFlag(HitResultFlags.Fatal),flags.HasFlag(HitResultFlags.Ineffective)));
        }
        catch(Exception ex) { ProjectileWarning(ex); }
    }
}
