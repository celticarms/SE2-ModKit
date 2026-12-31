using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Conveyors;
using System.Collections.Immutable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Units;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    // Require the actual conveyor component as well as a group that carries resources.
    // Generic mechanical tops and piston-only tops must not become rotor heads.
    private static bool CarriesResources(MechanicalBlockDefinition definition,bool hasConveyor)
    {
        if(!hasConveyor || definition.ConnectionGroups.IsDefaultOrEmpty) return false;
        var configuration=Singleton<DefinitionManager>.Instance.GetConfiguration<ConveyorSystemConfiguration>();
        return definition.ConnectionGroups.Any(group=>configuration.ConveyorConnectionTypes.Contains(group));
    }
    private static MotorStatorSpec DescribeMotor(HingeDefinition d,bool hasConveyor) =>
        new(d.Guid,CarriesResources(d,hasConveyor),d.ForceMax,d.VelocityMin,d.VelocityMax,
            d.VerticalOffsetMin,d.VerticalOffsetMax,d.Limits?.X,d.Limits?.Y,
            d.AllowedTopTypes.Select(type=>type.Guid).Order().ToImmutableArray());
    private static MotorHeadSpec? MotorHead(MechanicalTopDefinition d,bool hasConveyor)
    {
        var definitions=Singleton<DefinitionManager>.Instance;
        return definitions.GetDefinitionsOfTypeAndDescendants<HingeDefinition>().Any(h=>h.AllowedTopTypes.Contains(d.Type)) &&
            !definitions.GetDefinitionsOfTypeAndDescendants<PistonDefinition>().Any(p=>p.AllowedTopTypes.Contains(d.Type))
            ? new(d.Guid,CarriesResources(d,hasConveyor),d.Type.Guid) : null;
    }

    private sealed record Endpoint(CubeBlockComponent Block,ConnectionKind Kind,
        MechanicalBlockComponent? Link,MagneticBlockComponent? Magnet,IMechanicalBlockCounterpartProvider? Detector);

    private readonly Dictionary<long,Endpoint> connections=[];
    private ResourceTypeDefinition? electricity;
    private HashSet<Guid>? pistonTops,hingeTops;
    private bool connectionsStarted;

    private void TrackConnection(CubeBlockComponent block,long id)
    {
        try
        {
            MechanicalBlockComponent? link=null;
            MagneticBlockComponent? magnet=null;
            IMechanicalBlockCounterpartProvider? provider=null;
            foreach(var c in block.Entity.Components)
            {
                if(c is MechanicalBlockComponent m) link=m;
                if(c is MagneticBlockComponent g) magnet=g;
                if(c is IMechanicalBlockCounterpartProvider p) provider=p;
            }
            ConnectionKind? kind=link switch
            {
                PistonComponent=>ConnectionKind.Piston,
                HingeComponent=>ConnectionKind.Hinge,
                ConnectorComponent=>ConnectionKind.Connector,
                MechanicalTopComponent top=>TopKind(top),
                _=>magnet!=null ? ConnectionKind.LandingGear : null
            };
            if(kind==null) return;
            connections[id]=new(block,kind.Value,link,magnet,provider);
            ConnectionAccess.Kinds[id]=kind.Value;
        }
        catch(Exception ex) { Report(ex); }
    }

    private ConnectionKind TopKind(MechanicalTopComponent top)
    {
        if(top.ConnectedEntity is { } other)
        {
            foreach(var part in other.Components)
            {
                if(part is PistonComponent) return ConnectionKind.PistonHead;
                if(part is HingeComponent) return ConnectionKind.RotorHead;
            }
        }
        // A detached head has no peer to identify its role. Use declared compatibility
        // across the installed definitions and keep a generic top if both kinds accept it.
        if(pistonTops==null || hingeTops==null)
        {
            var definitions=Singleton<DefinitionManager>.Instance;
            pistonTops=definitions.GetDefinitionsOfTypeAndDescendants<PistonDefinition>()
                .SelectMany(d=>d.AllowedTopTypes).Select(t=>t.Guid).ToHashSet();
            hingeTops=definitions.GetDefinitionsOfTypeAndDescendants<HingeDefinition>()
                .SelectMany(d=>d.AllowedTopTypes).Select(t=>t.Guid).ToHashSet();
        }
        var type=top.Definition.Type.Guid;
        return (pistonTops.Contains(type),hingeTops.Contains(type)) switch
        {
            (true,false)=>ConnectionKind.PistonHead,
            (false,true)=>ConnectionKind.RotorHead,
            _=>ConnectionKind.MechanicalHead
        };
    }

    private ConnectionInfo ReadConnection(long id,Endpoint endpoint)
    {
        var grid=grids.GetValue(endpoint.Block.Grid,_=>new GridKey(++nextGrid)).Id;
        var link=endpoint.Link;
        var gear=endpoint.Magnet;
        var attached=link?.IsConnected ?? gear?.IsLocked==true;
        long? blockId=null,gridId=null,voxel=null;
        if(attached && (link?.ConnectedEntity ?? gear?.LockedEntity) is { } entity)
        {
            if(voxelIds.TryGetValue(entity,out var map)) voxel=map;
            foreach(var component in entity.Components)
            {
                if(component is CubeBlockComponent block && ids.TryGetValue(block,out var peer)) blockId=peer;
                var owner=component is CubeBlockComponent cube ? cube.Grid : component as CubeGridComponent;
                if(owner!=null && grids.TryGetValue(owner,out var key) && entityGrids.ContainsKey(key.Id)) gridId=key.Id;
            }
        }
        var mate=!attached && link is ConnectorComponent ? endpoint.Detector?.TryGetCounterpart() as ConnectorComponent : null;
        var ready=!attached && (gear?.ReadyToLockEntity!=null ||
            link is ConnectorComponent && endpoint.Block is PowerableBlockComponent { Functional:true,Enabled:true } &&
            mate!=null);
        long? candidate=null,readyBlock=null;
        if(ready && mate!=null)
            foreach(var component in mate.Entity.Components)
                if(component is CubeBlockComponent other && ids.TryGetValue(other,out var otherId) &&
                   grids.TryGetValue(other.Grid,out var otherGrid)){
                    readyBlock=otherId;
                    candidate=otherGrid.Id;
                    break;
                }
        if(ready && gear?.ReadyToLockEntity is {} detected)
            foreach(var component in detected.Components){
                var owner=component is CubeBlockComponent cube ? cube.Grid : component as CubeGridComponent;
                if(owner!=null && grids.TryGetValue(owner,out var key))candidate=key.Id;
            }
        var piston=link as PistonComponent;
        HingeReading? reading=null;
        if(link is HingeComponent hinge)
        {
            var angle=hinge.Entity.Data.Get<HingeComponent.HingeData>().CurrentAngle;
            reading=new(angle,hinge.Velocity,hinge.LocalMinLimit,hinge.LocalMaxLimit,hinge.EnableLocalLimits,
                hinge.Force,hinge.VerticalOffset,hinge.Locked);
        }
        return new(id,grid,endpoint.Kind,attached,blockId,gridId)
        {
            ConveyorConnected=endpoint.Block.Entity.TryGet<MechanicalConveyorComponent>()?.IsConnected,
            VoxelMapId=voxel,Ready=ready,ReadyGridId=candidate,ReadyBlockId=readyBlock,AutoLock=gear?.AutoLock,Parking=gear?.ParkingControlEnabled,
            Hinge=reading,MinDistance=piston?.DistanceMin,MaxDistance=piston?.DistanceMax
        };
    }

    private void SampleConnections()
    {
        try
        {
            if(!connectionsStarted)
            {
                connectionsStarted=true;
                JointAccess.Drive=DriveJoint;
                JointAccess.Limits=SetJointLimits;
                JointAccess.Force=SetPistonForce;
                Volatile.Write(ref ConnectionAccess.Request,RequestLink);
                try
                {
                    electricity=Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<ResourceTypeDefinition>()
                        .Where(t=>t.FlowRateUnits==Unit.Kilowatts && !t.RequiresConveyors).SingleOrDefault();
                }
                catch(Exception ex) { Report(ex); }
            }
            StopDrives();
            var devices=new Dictionary<long,ConnectionInfo>(connections.Count);
            foreach(var (id,endpoint) in connections)
            {
                try
                {
                    if(!endpoint.Block.IsDestroyed) devices[id]=ReadConnection(id,endpoint);
                }
                catch(Exception ex) { Report(ex); }
            }

            var links=new List<(long,long,GridLinkKind)>();
            var logical=new HashSet<long>();
            var electrical=new HashSet<long>();
            var systems=new HashSet<ConveyorSystemComponent>();
            foreach(var (id,entry) in entityGrids)
            {
                var grid=entry.Grid;
                void Add(Entity entity,GridLinkKind kind,HashSet<long> seen)
                {
                    if(entity.TryGet<CubeGridComponent>() is not { } other || !grids.TryGetValue(other,out var key)) return;
                    if(key.Id!=id) links.Add((id,key.Id,kind));
                    seen.Add(key.Id);
                }
                try
                {
                    if(logical.Add(id))
                        foreach(var entity in grid.GetAllGridsInShip()) Add(entity,GridLinkKind.Logical,logical);
                    if(electricity!=null && electrical.Add(id) && grid.Entity.TryGet<ConveyorSystemComponent>() is { HasConnectedSystems:true } system)
                    {
                        systems.Clear();
                        system.ConveyorGroupConnections.GetConnectedSystems(system,
                            new IConveyorGroupConnections.LinkFilterArgs(electricity),systems);
                        foreach(var other in systems) Add(other.Entity,GridLinkKind.Electrical,electrical);
                    }
                }
                catch(Exception ex) { Report(ex); }
            }
            ConnectionAccess.Current=new(devices,entityGrids.Keys,links);
        }
        catch(Exception ex) { Report(ex); }
    }

    private async Task<bool> Latch(long port,long peer,long viewer,CancellationToken token)
    {
        if(closed)return false;
        var scene=Session.Scene;
        await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS())return false;
        if(!CanWrite(port,viewer) || !CanWrite(peer,viewer))throw new InvalidOperationException("Both ports must be editable.");
        if(!connections.TryGetValue(port,out var own) || !connections.TryGetValue(peer,out var target) ||
           own.Block.Grid==target.Block.Grid || own.Link is not ConnectorComponent a || target.Link is not ConnectorComponent b)
            throw new InvalidOperationException("Connector pair unavailable.");
        if(own.Block is not PowerableBlockComponent {Working:true} || target.Block is not PowerableBlockComponent {Working:true})
            throw new InvalidOperationException("Both connectors must have power.");
        if(ReadConnection(port,own).ReadyBlockId!=peer || ReadConnection(peer,target).Attached)
            throw new InvalidOperationException("Docking peer changed.");
        if(!a.TryConnect(b))throw new InvalidOperationException("Native latch rejected the connector pair.");
        return true;
    }

    private async Task<bool> RequestLink(long id,long identity,ConnectionCommand command,long? target,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=identity || !connections.TryGetValue(id,out var endpoint)) return false;
        var live=ReadConnection(id,endpoint);
        if(!live.Accepts(command) || target.HasValue && (command switch
        {
            ConnectionCommand.Connect=>live.ReadyBlockId,
            ConnectionCommand.Disconnect=>live.OtherBlockId,
            ConnectionCommand.Lock=>live.ReadyGridId,
            _=>live.OtherGridId
        })!=target)return false;
        if(!MayUseUnrestricted(id,identity) && !(endpoint.Magnet!=null && OwnsBareMagnet(endpoint.Block,identity)))return false;
        switch(command)
        {
            case ConnectionCommand.Attach: ((ToppedMechanicalBlockComponent)endpoint.Link!).RequestAttachTop(); break;
            case ConnectionCommand.Detach: ((ToppedMechanicalBlockComponent)endpoint.Link!).RequestDetachTop(); break;
            case ConnectionCommand.Connect: ((ConnectorComponent)endpoint.Link!).RequestConnect(); break;
            case ConnectionCommand.Disconnect: ((ConnectorComponent)endpoint.Link!).RequestDisconnect(); break;
            case ConnectionCommand.Lock: endpoint.Magnet!.RequestLock(); break;
            case ConnectionCommand.Unlock: endpoint.Magnet!.RequestUnlock(); break;
            case ConnectionCommand.EnableAutoLock:
            case ConnectionCommand.DisableAutoLock:
                endpoint.Magnet!.AutoLock=command==ConnectionCommand.EnableAutoLock;
                return endpoint.Magnet.AutoLock==(command==ConnectionCommand.EnableAutoLock);
            case ConnectionCommand.EnableParking:
            case ConnectionCommand.DisableParking:
                endpoint.Magnet!.ParkingControlEnabled=command==ConnectionCommand.EnableParking;
                return endpoint.Magnet.ParkingControlEnabled==(command==ConnectionCommand.EnableParking);
            case ConnectionCommand.Extend:
            case ConnectionCommand.Retract:
            case ConnectionCommand.Reverse:
                var piston=(PistonComponent)endpoint.Link!;
                if(piston.Velocity==0 || piston.Locked) return false;
                piston.SetVelocity(command switch
                {
                    ConnectionCommand.Extend=>Math.Abs(piston.Velocity),
                    ConnectionCommand.Retract=>-Math.Abs(piston.Velocity),
                    _=>-piston.Velocity
                });
                break;
            default: return false;
        }
        return true;
    }

    private void ForgetConnection(long id)
    {
        drives.Remove(id);
        connections.Remove(id);
        ConnectionAccess.Kinds.TryRemove(id,out _);
    }

    private void CloseConnections()
    {
        if(JointAccess.Drive?.Target==this)JointAccess.Drive=null;
        if(JointAccess.Force?.Target==this)JointAccess.Force=null;
        if(JointAccess.Limits?.Target==this)JointAccess.Limits=null;
        StopDrives(true);
        connections.Clear();
        ConnectionAccess.Reset();
    }
}
