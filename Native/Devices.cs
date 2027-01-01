using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Detectors;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Doors;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.Wheels;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Sound;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Tools;
using Keen.VRage.Library.Units;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    // Capture the typed components once per placement. Only immutable values leave the server scene.
    private readonly Dictionary<long,Func<DeviceInfo>> instruments=new();

    // The client registers BLOCK_SIZE during startup. Evaluating it earlier produces
    // a warning that SE2 subsequently reports as an exception at shutdown.
    private static string DeviceName(CubeBlockComponent block,Keen.VRage.Library.Localization.LocalizableText name)
    {
        if(ClientAccess.Current is not { Number:>0 } &&
            name.RawText?.Contains("{BLOCK_SIZE:",StringComparison.Ordinal)==true)
            return ClientAccess.Definitions.TryGetValue(block.Definition.Guid,out var definition)
                ? definition.DisplayName : block.Definition.DebugNameShort ?? "";
        return name.ToString();
    }

    private void TrackDevice(CubeBlockComponent block,long id)
    {
        try { TrackResources(block,id); } catch(Exception ex) { Report(ex); }
        if(block is not FunctionalBlockComponent terminal) return;
        DeviceInfo Read(DeviceKind kind) => new(kind,DeviceName(block,terminal.DisplayName),terminal.Functional,terminal.Working,
            (terminal as PowerableBlockComponent)?.Enabled,terminal.ShowOnHud);
        Func<DeviceInfo> BindDevice()
        {
            // SE2 can assign custom component tags. Identify capabilities by the actual
            // component class, including derived server implementations.
            T? Find<T>() where T:class
            {
                foreach(var part in block.Entity.Components) if(part is T match) return match;
                return null;
            }
            string key=block.Definition.DebugNameShort ?? "";
            bool Named(string word) => key.Contains(word,StringComparison.OrdinalIgnoreCase);
            if(MedicalReader(block,Read) is { } medical) return medical;
            if(LightReader(block,id,Read) is { } lighting) return lighting;
            if(Find<EventControllerServerComponent>() is { } events)
                return ReadController(block,id,events,Find<EventControllerStateComponent>(),Read);
            if(Find<BlockToolbarServerComponent>() is { } panel && IsButtonPanel(block.Definition))
                return ButtonPanelReader(block,id,panel,Read);
            if(Find<Keen.Game2.Simulation.GameSystems.Antennas.AntennaComponent>() is { } radio)
            {
                radios[id]=radio;
                return ()=>Read(DeviceKind.RadioAntenna) with { Radio=ReadRadio(radio,terminal) };
            }
            if(Find<WindTurbineComponent>()!=null) return ()=>Read(DeviceKind.WindTurbine);
            if(Find<Keen.Game2.Simulation.WorldObjects.Weapons.ProjectileWeaponComponent>() is { } weapon)
                return WeaponReader(block,id,weapon,Read);
            if(Find<Keen.Game2.Simulation.WorldObjects.Weapons.TimerExplosiveBlockComponent>() is { } warhead)
            {
                warheads[id]=warhead;
                return ()=>Read(DeviceKind.Warhead) with { Warhead=SampleWarhead(warhead) };
            }
            if(Find<DoorComponent>() is { } door)
                return ()=>Read(DeviceKind.Door) with { Door=new(door.DoorState switch
                {
                    DoorState.Open=>DoorMotion.Open, DoorState.Opening=>DoorMotion.Opening,
                    DoorState.Closing=>DoorMotion.Closing, _=>DoorMotion.Closed
                },door.DoorOpeningData.OpenRatio) };
            if(Find<SensorComponent>() is { } sensor)
                return ()=>Read(DeviceKind.Sensor) with { Sensor=new(sensor.IsEntityDetected,sensor.DetectsPlayers,sensor.DetectsFloatingObjects) };
            if(Find<OreDetectorBlockComponent>() is { } detector)
            {
                var scanner=Find<Keen.VRage.Voxels.Components.OreDetectorComponent>();
                return ()=>Read(DeviceKind.OreDetector) with { Broadcast=detector.Broadcast,DetectionRange=scanner?.Range };
            }
            if(Find<TimerBlockServerComponent>() is { } timer)
            {
                var sound=Find<SilentModeComponent>();
                TrackTimer(id,timer);
                return ()=>Read(DeviceKind.Timer) with
                {
                    TriggerSeconds=(float)timer.Duration.TotalSeconds, Timer=SampleTimer(timer,sound)
                };
            }
            if(Find<PistonComponent>() is { } piston)
                return ()=>Read(DeviceKind.Piston) with { Piston=new(piston.CurrentPosition,piston.Velocity,piston.LocalDistanceMin,piston.LocalDistanceMax) };
            if(Find<ConnectorComponent>() is { } connector)
                return ()=>Read(DeviceKind.Connector) with { Connected=connector.IsConnected };
            if(Find<CockpitComponent>() is { } cockpit)
                return CockpitReader(block,cockpit,Find<SeatComponent>(),Read);
            if(Find<ThrusterComponent>() is { } thruster)
                return ThrusterReader(block,thruster,Read);
            if(Find<WheelCornerModuleComponent>() is { } suspension)
                return SuspensionReader(block,suspension,Read);
            if(Find<GyroscopeComponent>()!=null) return ()=>Read(DeviceKind.Gyroscope);
            if(Find<SolarGeneratorComponent>()!=null) return ()=>Read(DeviceKind.SolarPanel);
            if(Find<Keen.Game2.Simulation.WorldObjects.Tools.Voxels.DrillComponent>()!=null || Find<DrillBlockToolComponent>()!=null) return ()=>Read(DeviceKind.Drill);
            if(Converter(block) is { } machine)
            {
                var kind=ProductionKind(block.Definition);
                return ()=>Read(kind) with { Crafting=ObserveProduction(id,machine) };
            }
            if(Find<ResourceContainerComponent>() is { } tank)
            {
                if(IsElectric(tank)) return ()=>Read(DeviceKind.Battery) with { Battery=SampleBattery(tank) };
                if(tank.ResourceType.StorageUnits==Unit.Liters &&
                    (block.Definition.BlockKind?.Name.TextId.String is "TankHydrogen" or "TankOxygen" ||
                     Named("HydrogenTank") || Named("OxygenTank")))
                {
                    gasTanks[id]=tank;
                    return ()=>Read(DeviceKind.GasTank) with {
                        FillRatio=(float)tank.CurrentChargeLevel, Stockpile=tank.Mode==ContainerMode.Charge, GasDischargeOnly=tank.Mode==ContainerMode.Discharge };
                }
            }
            if(Named("CargoContainer") && Find<Keen.Game2.Simulation.WorldObjects.Items.InventoryComponent>()!=null)
                return ()=>Read(DeviceKind.Cargo);
            if(PowerOutputAccess.Current.ContainsKey(id)) return ()=>Read(DeviceKind.PowerProducer);
            return ()=>Read(terminal is PowerableBlockComponent ? DeviceKind.Switch : DeviceKind.Terminal);
        }
        try
        {
            var read=WithToolbars(block,id,BindDevice());
            instruments[id]=read;
            DeviceAccess.Current[id]=read();
        }
        catch(Exception ex) { Report(ex); }
    }

    private async Task RefreshDevices()
    {
        var scene=Session.Scene;
        try
        {
            while(!closed)
            {
                await Task.Delay(200).ConfigureAwait(false);
                if(closed) break;
                await scene.MoveToDCS();
                if(closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading) break;
                try { SampleResources(); } catch(Exception ex) { Report(ex); }
                SampleFloatingObjects();
                SyncSafeZones();
                foreach(var (id,read) in instruments)
                {
                    try
                    {
                        var next=read();
                        if(!DeviceAccess.Current.TryGetValue(id,out var current) || next!=current)
                            DeviceAccess.Current[id]=next;
                    }
                    catch(Exception ex) { DeviceAccess.Current.TryRemove(id,out _); Report(ex); }
                }
                DispatchSlotChanges();
            }
        }
        catch(Exception ex) { if(!closed) Report(ex); }
    }
}
