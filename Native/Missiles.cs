using Keen.Game2.Simulation.GameSystems.GameTimes;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

// Only value snapshots leave the server scene. SE2's public projectile object builder exposes
// the active simulated shots without subscribing to replication internals or modifying a shot.
internal sealed record MissileSnapshot(TimeSpan Time,List<MissileReading> Shots);

public sealed partial class BlockObserver
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        System.Collections.Frozen.FrozenDictionary<Guid,BlockSpecialization>,Dictionary<Guid,AmmoSpec>> missileCatalogs=new();

    internal static AmmoSpec ObservedAmmo(ProjectileDefinition definition)
    {
        if(definition is SimulatedProjectileDefinition { ExplosionDefinition:not null } &&
            ClientAccess.Current?.Session.Specializations is { } catalog &&
            missileCatalogs.GetValue(catalog,static data=>MissileTracker.WeaponCatalog(data.Values))
                .TryGetValue(definition.Guid,out var ammo)) return ammo;
        return DescribeProjectile(definition);
    }

    internal static Func<Task<MissileSnapshot?>>? MissileSource;
    private void OpenMissiles()=>Volatile.Write(ref MissileSource,CaptureMissiles);
    private void CloseMissiles()=>Volatile.Write(ref MissileSource,null);

    private async Task<MissileSnapshot?> CaptureMissiles()
    {
        if(closed) return null;
        try
        {
            var scene=Session.Scene;
            if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
            if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS()) return null;
            var system=Session.SessionComponents.TryGet<ProjectileSystemSessionComponent>();
            var clock=Session.SessionComponents.TryGet<GameTimeSessionComponent>();
            if(system==null || clock==null) return null;
            var builder=new ProjectileSystemSessionComponentObjectBuilder {
                ShouldSerializeEntity=static (_,_)=>true,SimulatedProjectiles=[]
            };
            system.Serialize(builder);
            var result=new MissileSnapshot(TimeSpan.FromTicks(clock.CurrentGameTime.Ticks),[]);
            if(builder.SimulatedProjectiles==null) return result;
            static WorldPoint Point(Vector3D v)=>new(v.X,v.Y,v.Z);
            foreach(var shot in builder.SimulatedProjectiles)
            {
                if(shot.ProjectileDefinition is not { } def) continue;
                long? source=null;
                if(shot.SourceEntity?.TryGet<CubeBlockComponent>() is { } block && ids.TryGetValue(block,out var id))
                    source=id;
                var ammo=source.HasValue ? DeviceAccess.Current.GetValueOrDefault(source.Value)?.Weapon?.LoadedProjectile : null;
                if(ammo?.Projectile!=def.Guid && shot.Owner is { } shooter && shooter.IsValid() &&
                    ClientAccess.Current?.Session.Character is { } body && body.IdentityId==(long)shooter &&
                    body.EquippedTool?.Gun?.LoadedProjectile is { } held && held.Projectile==def.Guid)
                {
                    ammo=held;
                    source??=body.EquippedTool.EntityId;
                }
                if(ammo?.Projectile!=def.Guid) ammo=ObservedAmmo(def);
                if(!ammo.IsMissile) continue;
                var position=Point(shot.Transform.Position);
                result.Shots.Add(new(0,ammo,source,shot.Owner is { } owner && owner.IsValid() ? (long)owner : null,
                    position,position,Point(shot.Velocity+shot.InheritedVelocity),shot.ProjectileCurrentIntegrity,
                    shot.FlightTime,false));
            }
            return result;
        }
        catch(Exception ex)
        {
            if(!closed) LoaderRuntime.Log($"Missile snapshots unavailable, using visual segments: {ex.Message}");
            return null;
        }
    }
}

public sealed partial class ClientObserver
{
    private Task<MissileSnapshot?>? pendingMissiles;
    private readonly List<ProjectileImpact> pendingHits=[];
    private readonly MissileTracker missileTracker=new();
    private bool visualMissiles,hadMissiles;

    private void FlushMissiles(ProjectileFrame? effects)
    {
        if(closed) return;
        var read=Volatile.Read(ref BlockObserver.MissileSource);
        if(!visualMissiles && read!=null)
        {
            if(effects!=null)
                foreach(var hit in effects.Impacts)
                    if(pendingHits.Count<ProjectileBudget) pendingHits.Add(hit);
            if(pendingMissiles is { IsCompleted:false }) return;
            if(pendingMissiles!=null)
            {
                if(pendingMissiles.GetAwaiter().GetResult() is { } snapshot)
                {
                    var frame=missileTracker.Advance(snapshot.Time,snapshot.Shots,pendingHits);
                    if(hadMissiles || frame.Active.Count!=0) ModManager.Dispatch(context=>context.Publish(frame));
                    hadMissiles=frame.Active.Count!=0;
                }
                else visualMissiles=true;
                pendingHits.Clear();
            }
            if(!visualMissiles) { pendingMissiles=read(); return; }
        }
        pendingMissiles=null;
        pendingHits.Clear();
        if(hadMissiles) ModManager.Dispatch(context=>context.Publish(MissileFrame.Empty));
        hadMissiles=false;
        if(effects!=null && effects.Traces.Any(t=>t.Ammo.IsMissile))
        {
            var frame=MissileTracker.Segments(effects);
            ModManager.Dispatch(context=>context.Publish(frame));
        }
    }
}
