using System.Collections.Frozen;
using System.Collections.Immutable;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Gravity;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Detectors;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Doors;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Units;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    // Use actual attached components. Where an inventory, seat or tank is shared between
    // different kinds of block, require the definition's untranslated block kind as well.
    private static BlockSpecialization? Capability(Definition part,string? kind,bool inventory,CubeBlockDefinition block,bool mechanicalConveyor,
        EntityCompositeDefinition composite) => part switch
    {
        Keen.VRage.Voxels.Components.OreDetectorComponentDefinition d => new OreDetectorSpec(d.Guid,d.Range),
        Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights.LightDefinition d=>DescribeLamp(d,kind),
        Keen.Game2.Simulation.WorldObjects.Shared.InteractionStatModifierDefinition d when IsMedicalRoom(block) =>
            MedicalSpec(d,composite),
        MagneticBlockDefinition d=>new LandingGearSpec(d.Guid,
            composite.Definitions.OfType<MagneticBlockDetectionDefinition>().FirstOrDefault()?.MaxAlignmentAngle),
        DoorServerDefinition d => new DoorSpec(d.Guid,d.OpeningDuration),
        SensorComponentDefinition d => new SensorSpec(d.Guid,
            new(d.InitialDetectionBoxSize.X,d.InitialDetectionBoxSize.Y,d.InitialDetectionBoxSize.Z),
            new(d.MaxDetectionBoxSize.X,d.MaxDetectionBoxSize.Y,d.MaxDetectionBoxSize.Z)),
        Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar.EventControllerServerDefinition d => new EventControllerSpec(d.Guid),
        TimerBlockDefinition d => new TimerSpec(d.Guid,d.DurationMin,d.DurationMax),
        SeatComponentDefinition d when kind is "Cockpit" or "CockpitFighter" or "SeatControl" or "SeatFlight" =>
            new CockpitSpec(d.Guid,d.SeatType.Id.String,inventory),
        ConnectorDefinition d when d.ConnectorSize!=null => new ConnectorSpec(d.Guid,d.ConnectorSize.Guid),
        HingeDefinition d=>DescribeMotor(d,mechanicalConveyor),
        MechanicalTopDefinition d when MotorHead(d,mechanicalConveyor) is { } head=>head,
        PistonDefinition d => new PistonSpec(d.Guid,d.DistanceMin,d.DistanceMax,d.VelocityMin,d.VelocityMax,d.ForceMax),
        GyroscopeDefinition d => new GyroSpec(d.Guid,d.MaxTorque),
        ThrusterDefinition d => new ThrustSpec(d.Guid,d.ThrustPower,d.ThrustClass.String,
            d.ResourcesRequiredToThrust is { } cost ? (decimal)cost : null),
        GravityGeneratorDefinition d => new GravitySpec(d.Guid,d.MinGravitationalAcceleration,d.MaxGravitationalAcceleration),
        SolarGeneratorDefinition d when d.ResourceType?.FlowRateUnits==Unit.Kilowatts =>
            new SolarSpec(d.Guid,(float)d.MaxOutput/1000f,(decimal)d.EfficiencyMultiplier),
        WindTurbineDefinition d when d.ResourceType?.FlowRateUnits==Unit.Kilowatts =>
            new WindSpec(d.Guid,(float)d.MaxOutput/1000f,d.OptimalDistanceToGroundHeight,d.OptimalAirDensity,d.ProbingRayCount),
        // SE2 stores electrical charge in kW-seconds. The inventory-based subtype inherits these limits.
        ResourceContainerDefinition d when (kind=="PowerBattery" || d is ResourceContainerInventoryDefinition) &&
            d.ResourceType is { StorageUnits:Unit.KilowattHours,FlowRateUnits:Unit.Kilowatts } =>
            new BatterySpec(d.Guid,(float)d.MaxCapacity/3600000f,(float)d.MaxChargingRate/1000f,(float)d.MaxDischargeRate/1000f),
        ResourceContainerDefinition d when (kind is "TankHydrogen" or "TankOxygen") && d.ResourceType?.StorageUnits==Unit.Liters =>
            new GasTankSpec(d.Guid,d.ResourceType.Guid,(float)d.MaxCapacity),
        InventoryDefinition d when kind=="CargoContainer" => new CargoSpec(d.Guid,(decimal)d.MaxMass,d.MaxStacks),
        ProjectileWeaponDefinition d when kind is "WeaponGatlingCannon" or "WeaponRocketLauncherBlock" or
            "WeaponGatlingTurret" or "WeaponInteriorTurret" or "WeaponRocketTurret" =>
            new ProjectileWeaponSpec(d.Guid,d.RoundsPerMinute,d.CooldownTime,d.ReloadTime,d.MaxAngleDeviation,
                d.MaxCapacity,d.ConsumedAmmoPerRound,d.AmmoTypes.IsDefaultOrEmpty ? [] : d.AmmoTypes.Select(a=>a.Guid).ToImmutableArray()),
        Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar.BlockToolbarServerDefinition d when ButtonSpec(d,block) is { } buttons => buttons,
        Keen.Game2.Simulation.GameSystems.Antennas.AntennaDefinition d=>new AntennaSpec(d.Guid,d.MaxBroadcastRange),
        TimerExplosiveBlockDefinition d => new WarheadSpec(d.Guid,d.DefaultTimeToExplosion)
        {
            ExplosionRadius=d.Explosion.ExplosionRadius,
            Damage=d.Explosion.DamageTypeToDamage.Sum(pair=>pair.Value)
        },
        _ => null
    };

    private FrozenDictionary<Guid,BlockSpecialization> ReadSpecializations()
    {
        var found=new Dictionary<Guid,BlockSpecialization>();
        var ambiguous=new HashSet<Guid>();
        int errors=0;
        var ammunition=new Dictionary<Guid,AmmoSpec>();
        var ammoTypes=new Dictionary<Guid,AmmoDefinition>();
        try
        {
            var config=Singleton<DefinitionManager>.Instance.GetConfiguration<AmmoDefinitionsConfiguration>();
            foreach(var entry in config.AmmoTypes)
            {
                if(entry.Value.ProjectileDefinition is not { } projectile) continue;
                var item=entry.Key.Guid;
                ammoTypes[item]=entry.Value;
                ammunition[item]=DescribeAmmo(item,entry.Value,projectile);
            }
        }
        catch(Exception ex) { LoaderRuntime.Log($"Ammunition definitions unavailable: {ex.Message}"); }
        foreach(var composite in Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<EntityCompositeDefinition>())
        {
            if(composite.Definitions.IsDefaultOrEmpty) continue;
            try
            {
                CubeBlockDefinition? block=null;
                bool inventory=false,multiple=false,mechanicalConveyor=false;
                foreach(var part in composite.Definitions)
                {
                    if(part is InventoryDefinition) inventory=true;
                    if(part is Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Conveyors.MechanicalConveyorDefinition)
                        mechanicalConveyor=true;
                    if(part is not CubeBlockDefinition cube) continue;
                    if(block!=null && block.Guid!=cube.Guid) { multiple=true; break; }
                    block=cube;
                }
                if(multiple || block==null || ambiguous.Contains(block.Guid)) continue;
                var id=block.Guid;
                string? kind=block.BlockKind?.Name.TextId.String;
                float? power=block is PowerableBlockDefinition { ConsumedResource: { } resource } &&
                    resource.Type?.FlowRateUnits==Unit.Kilowatts ? (float)resource.Amount/1000f : null;
                if(block is FunctionalBlockDefinition && !found.ContainsKey(id))
                    found.Add(id,new FunctionalSpec(id) { KindKey=kind,BasePowerInputMW=power });
                foreach(var part in composite.Definitions)
                {
                    if(part==null || Capability(part,kind,inventory,block,mechanicalConveyor,composite) is not { } next) continue;
                    if(found.TryGetValue(id,out var prior) && prior is not FunctionalSpec && prior.ComponentId!=next.ComponentId)
                    {
                        // Do not let definition enumeration order select a machine on a multi-component block.
                        ambiguous.Add(id);
                        found.Remove(id);
                        break;
                    }
                    if(next is ProjectileWeaponSpec gun && part is ProjectileWeaponDefinition weapon)
                    {
                        var defaults=gun.AmmoTypes.Where(ammunition.ContainsKey).Select(item=>ammunition[item]).ToImmutableArray();
                        var effective=ImmutableArray.CreateBuilder<AmmoSpec>();
                        foreach(var magazine in defaults)
                        {
                            var ammo=ammoTypes[magazine.Item];
                            if(weapon.GetProjectile(ammo) is { } projectile)
                                effective.Add(DescribeAmmo(magazine.Item,ammo,projectile) with { Recoil=weapon.Recoil });
                        }
                        next=gun with { Turret=ReadTurretSpec(composite),Ammunition=defaults,EffectiveAmmunition=effective.ToImmutable(),BarrelType=weapon.BarrelDummyType?.DebugNameShort };
                    }
                    found[id]=next with { KindKey=kind,BasePowerInputMW=power };
                }
            }
            catch(Exception ex)
            {
                if(++errors<=3) LoaderRuntime.Log($"Block capability unavailable: {ex.Message}");
            }
        }
        ReadLampDefaults(found);
        LoaderRuntime.Log($"Block catalog: {found.Count} capabilities, {ambiguous.Count} ambiguous, {errors} errors.");
        try { ReadBatteryDefaults(found); }
        catch(Exception ex) { LoaderRuntime.Log($"Battery defaults unavailable: {ex.Message}"); }
        return found.ToFrozenDictionary();
    }
}
