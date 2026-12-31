using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.GameSystems.Movement;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Atmosphere;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.Wheels;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Components;
using Keen.VRage.Physics.Data;
using Keen.VRage.Water;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private sealed class HullSample
    {
        internal long Next;
        internal int Count;
        internal float? Base;
    }
    private readonly ConditionalWeakTable<CubeGridComponent,HullSample> hulls=new();

    // Avoid visiting a large ship again for every cockpit on it. Subtract inventories,
    // passengers and other component mass from the computed grid mass.
    private float? DryMass(CubeGridComponent grid,float? total)
    {
        if(!total.HasValue) return null;
        var sample=hulls.GetOrCreateValue(grid);
        var now=Environment.TickCount64;
        int count=grid.CubeBlockStorage.CubeBlockCount;
        if(now>=sample.Next || count!=sample.Count)
        {
            double extra=0;
            foreach(var block in grid.CubeBlockStorage.GetAllCubeBlocks())
                if(block!=null) extra+=IDynamicMassProvider.CollectDynamicMassFor(block.Entity);
            double mass=total.Value-extra;
            sample.Base=mass>=0 ? (float)mass : null;
            sample.Next=now+1000;
            sample.Count=count;
        }
        return sample.Base;
    }

    private Func<DeviceInfo> CockpitReader(CubeBlockComponent block,CockpitComponent cockpit,
        SeatComponent? seat,Func<DeviceKind,DeviceInfo> read)
    {
        return ()=>
        {
            var state=read(DeviceKind.Cockpit) with { Occupied=seat?.HasPilot,PilotIdentityId=SeatIdentity(seat),
                CockpitOptions=new(cockpit.TargetBasedGyro,cockpit.StallWarningEnabled) };
            try
            {
                var grid=block.Grid;
                var data=grid.Entity.Data;
                var gotControl=data.TryGet(out ControlData input);
                var canControl=cockpit.Entity==block.Entity && seat is { IsEnabled:true, IsFunctional:true } && state.Working;
                float? total=grid.Entity.TryGet<GridMassComputerComponent>()?.ComputedMass;
                ShipGravity? local=null;
                if(block.Entity.Data.TryGet(out WorldTransform transform))
                    local=Volatile.Read(ref GravityAccess.Current)?.At(Point(transform.Position));
                var controller=new ShipControllerReading(canControl,grid.HasActiveParkingBrake,data.Has<DampeningData>(),
                    WheelCornerModuleComponent.GetCornerModulesOnGrid(data).Length>0)
                {
                    AirDensity=data.TryGet(out AirData air) && float.IsFinite(air.Density)?air.Density:null,
                    TotalMass=total, BaseMass=DryMass(grid,total),
                    Movement=gotControl ? Point(input.Movement) : null,
                    Rotation=gotControl ? Point(input.Rotation) : null,
                    NaturalGravity=local?.Natural, ArtificialGravity=local?.Artificial
                };
                return state with { Controller=controller };
            }
            catch(Exception ex) { Report(ex); return state; }
        };
    }

    private Func<DeviceInfo> SuspensionReader(CubeBlockComponent block,WheelCornerModuleComponent suspension,
        Func<DeviceKind,DeviceInfo> read)
    {
        return ()=>
        {
            var state=read(DeviceKind.Suspension);
            try
            {
                var definition=suspension.Definition;
                var wheel=suspension.WheelEntity;
                var grid=block.Grid.Entity.Data;
                var reading=new SuspensionReading(wheel!=null,((IParkingBrake)suspension).IsParkingControlEnabled,
                    suspension.IsParked,suspension.CanPark,suspension.SuspensionStiffness,suspension.SuspensionDamping,
                    suspension.WheelRadius,definition.MaxSteeringAngle,definition.SteeringSpeed,
                    suspension.TangentialAccelerationRate,definition.MaxTorque)
                {
                    Extension=wheel==null ? null : suspension.CurrentSuspensionDistance,
                    SteeringAngle=wheel==null ? null : suspension.GetActualSteeringAngle(),
                    SpinSpeed=wheel==null ? null : suspension.CurrentSpinSpeed,
                    DynamicFriction=wheel?.TryGet<RigidBodyComponent>()?.RigidBodyDefinition.Material?.DynamicFriction,
                    GridMass=grid.TryGet(out RigidBodyMassProperties mass) ? mass.Mass : null,
                    WheelCount=suspension.GetCornerModulesOnThisGrid().Length
                };
                return state with { Suspension=reading };
            }
            catch(Exception ex) { Report(ex); return state; }
        };
    }

    private Func<DeviceInfo> ThrusterReader(CubeBlockComponent block,ThrusterComponent thruster,
        Func<DeviceKind,DeviceInfo> read)
    {
        var definition=thruster.Definition;
        var direction=block.BlockOrientation.TransformDirection(definition.ThrustDirection);
        var axis=Base6Directions.IntDirections[(int)direction];
        var rating=definition.ThrustPower;
        var classes=Singleton<DefinitionManager>.Instance.GetConfiguration<ThrustClassesConfiguration>();
        bool known=classes.ThrustClasses.TryGetValue(definition.ThrustClass,out var profile);
        return ()=>
        {
            var state=read(DeviceKind.Thrust) with { ThrustOverride=thruster.ThrustOverride };
            float? maximum=null,current=null;
            try
            {
                var data=block.Grid.Entity.Data;
                if(known)
                {
                    var air=data.TryGet(out AirData atmosphere) ? atmosphere.Density : 0f;
                    var wet=data.TryGet(out WaterSubmersionData water) ? water.Submersion : 0f;
                    float efficiency=GridMovementCollectorComponent.GetThrustEfficiency(in profile,air,wet);
                    if(float.IsFinite(efficiency)) maximum=rating*efficiency;
                }
                if(!state.Working || block.Entity.Data.Has<DisabledTag>() || maximum==0) current=0;
                else if(maximum is float available && block.Entity.Data.TryGet(out ThrustData status))
                {
                    if(status.MaxThrustPower<=0) current=0;
                    else if(thruster.ThrustOverride>0) current=available*thruster.ThrustOverride;
                    else if(data.TryGet(out VoluntaryThrustData request))
                    {
                        // Voluntary thrust is the normalized grid demand along each local axis.
                        var amount=Vector3.Dot(request.VoluntaryThrust,Base6Directions.Directions[(int)direction]);
                        if(float.IsFinite(amount)) current=available*Math.Clamp(amount,0,1);
                    }
                }
            }
            catch(Exception ex) { Report(ex); }
            return state with { Thruster=new(Cell(axis),rating,maximum,current) };
        };
    }
}
