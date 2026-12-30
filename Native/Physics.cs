using Keen.VRage.Core;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Permissions;
using Keen.Game2.Simulation.GameSystems.GameTimes;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using System.Runtime.CompilerServices;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly BodyReader gridBodies=new();
    private async Task<bool> ApplyGridImpulse(GridForce force,long player,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=player || !entityGrids.TryGetValue(force.GridId,out var grid) ||
            grid.Physics?.GridMotionType!=BodyArgs.Motion.Dynamic) return false;
        var entity=grid.Grid.Entity;
        var viewer=LocalIdentity();
        if(!viewer.IsValid() || (long)viewer!=player || entity.TryGet<OwnershipComponent>()?.Owner!=viewer ||
            Session.SessionComponents.TryGet<PermissionsSessionComponent>()?.CanPlaceBlock(entity,viewer)!=true) return false;
        var physics=Session.SessionComponents.Components.OfType<IPhysics>().FirstOrDefault();
        if(physics==null || !(physics.StepDelta>0)) return false;
        return ApplyBodyChange(entity,physics,force);
    }

    private static bool ApplyBodyChange(Entity entity,IPhysics physics,GridForce force)
    {
        var source=entity.Data;
        if(!physics.HasBody(source) || (force.ActiveOnly && !source.Has<ActiveTag>()) ||
            !source.TryGet(out RigidBodyData body) || !source.TryGet(out RigidBodyMassProperties mass) ||
            !source.TryGet(out WorldTransform world) || !(mass.Mass>0)) return false;
        static bool Valid(Vector3 p)=>float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
        Vector3 Impulse(WorldPoint v)
        {
            var value=new Vector3((float)v.X,(float)v.Y,(float)v.Z);
            if(force.Kind==GridForceKind.WorldImpulse) return value;
            if(force.Kind==GridForceKind.BodyForce) value=WorldTransform.TransformDirection(value,world);
            return value*physics.StepDelta;
        }
        var linear=Impulse(force.Linear);
        var angular=Impulse(force.Angular);
        if(!Valid(linear) || !Valid(angular)) return false;
        // Compute on a value copy and write both velocities together only after all checks pass.
        if(linear!=Vector3.Zero)
        {
            if(force.At is { } point && force.Kind!=GridForceKind.BodyForce)
                body.ApplyImpulseAt(mass,world,new(point.X,point.Y,point.Z),linear);
            else body.ApplyLinearImpulse(mass,linear);
        }
        if(angular!=Vector3.Zero) body.ApplyAngularImpulse(mass,world,angular);
        if(!Valid(body.LinearVelocity) || !Valid(body.AngularVelocity) ||
            (force.MaxSpeed is float max && body.LinearVelocity.Length()>max)) return false;
        return source.TryWrite(body);
    }
}

public sealed partial class ClientObserver
{
    private readonly BodyReader characterBodies=new();
}

// Each observer reads only its own scene on DCS. Engine references stay with that observer.
internal sealed class BodyReader
{
    private IPhysics? simulation;
    private sealed class Previous
    {
        internal TimeSpan? Time;
        internal WorldPoint Velocity;
        internal WorldPoint? Acceleration;
    }
    private readonly ConditionalWeakTable<Entity,Previous> history=new();
    private bool warning;

    private static WorldPoint Point(Vector3D value) => new(value.X,value.Y,value.Z);

    internal PhysicsInfo? Read(Entity services,Entity entity,BodyArgs.Motion motion,
        Func<CubeGridComponent,float?,float?>? dryMass=null)
    {
        try
        {
            var source=entity.Data;
            if(!source.TryGet(out RigidBodyData body) || !source.TryGet(out WorldTransform world)) return null;
            float? mass=null;
            WorldPoint? center=null,local=null;
            if(source.TryGet(out RigidBodyMassProperties properties))
            {
                var offset=(Vector3D)properties.CenterOfMass;
                center=Point(WorldTransform.Transform(offset,world));
                local=Point(offset);
                mass=properties.Mass;
            }
            simulation ??= services.Components.OfType<IPhysics>().FirstOrDefault();
            var kind=motion switch
            {
                BodyArgs.Motion.Dynamic=>RigidBodyMotion.Dynamic,
                BodyArgs.Motion.Static=>RigidBodyMotion.Static,
                BodyArgs.Motion.Kinematic=>RigidBodyMotion.Kinematic,
                _=>throw new NotSupportedException($"Unknown native body motion {motion}")
            };
            float? total=null,hull=null;
            if(dryMass!=null && entity.TryGet<CubeGridComponent>() is { } grid)
            {
                total=entity.TryGet<GridMassComputerComponent>()?.ComputedMass;
                try { hull=dryMass(grid,total); }
                catch(Exception ex)
                {
                    if(!warning) LoaderRuntime.Log($"Grid dry mass unavailable: {ex.Message}");
                    warning=true;
                }
            }
            var velocity=Point(body.LinearVelocity);
            var prior=history.GetOrCreateValue(entity);
            var now=services.TryGet<GameTimeSessionComponent>()?.FrameTime;
            if(prior.Time!=now)
            {
                prior.Acceleration=prior.Time is { } start && now is { } end ?
                    PhysicsAccess.Difference(prior.Velocity,velocity,end-start) : null;
                prior.Velocity=velocity;
                prior.Time=now;
            }
            return new(kind,source.Has<ActiveTag>(),simulation?.HasBody(source),mass,local,center,
                Point(body.LinearVelocity),Point(body.AngularVelocity),
                Point(WorldTransform.TransformDirectionInv(body.LinearVelocity,world)),
                Point(WorldTransform.TransformDirectionInv(body.AngularVelocity,world)))
            {
                Gravity=source.TryGet(out GravityEffectData field) ? Point(field.GravitySum) : null,
                BaseMass=hull,TotalMass=total,
                LinearAcceleration=prior.Acceleration
            };
        }
        catch(Exception ex)
        {
            if(!warning) LoaderRuntime.Log($"Body motion unavailable: {ex.Message}");
            warning=true;
            return null;
        }
    }
}
