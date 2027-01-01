using System.Collections.Concurrent;

namespace SE2ML;

public enum DeviceKind
{
    Terminal, Switch, Door, Sensor, OreDetector, Timer, Piston, Connector, Cockpit, Thrust,
    Gyroscope, SolarPanel, Battery, GasTank, Cargo, Production, Assembler, Refinery, Drill,
    GatlingGun, RocketLauncher, GatlingTurret, RocketTurret, InteriorTurret, ProjectileWeapon, Suspension,
    Warhead, ProgrammableBlock, JumpDrive, ButtonPanel, RadioAntenna, WindTurbine, PowerProducer, AirVent, CameraBlock, CryoChamber,
    OffensiveCombat, DefensiveCombat, LaserAntenna, TurretController, EventController,
    MergeBlock, InteriorLight, ReflectorLight, OxygenFarm, MedicalRoom, SafeZone, Searchlight
}

public enum DoorMotion { Closed, Opening, Open, Closing }
public sealed record DoorReading(DoorMotion Motion,float OpenRatio);
public sealed record PistonReading(float Position,float Velocity,float MinLimit,float MaxLimit);
public sealed record SensorReading(bool Active,bool DetectPlayers,bool DetectFloatingObjects);
public sealed record BatteryReading(float CurrentMWh,float CapacityMWh,float FlowMW)
{
    public BatteryChargeMode? ChargeMode { get; init; }
}

/// <summary>Read-only server snapshot. Null properties have no corresponding native reading.</summary>
public sealed partial record DeviceInfo(DeviceKind Kind,string Name,bool Functional,bool Working,bool? Enabled,bool ShowOnHud)
{
    public EventControllerReading? EventController { get; init; }
    public TurretReading? Turret { get; init; }
    public ButtonPanelReading? Buttons { get; init; }
    public RadioReading? Radio { get; init; }
    public WarheadReading? Warhead { get; init; }
    public WeaponReading? Weapon { get; init; }
    public DoorReading? Door { get; init; }
    public PistonReading? Piston { get; init; }
    public SensorReading? Sensor { get; init; }
    public BatteryReading? Battery { get; init; }
    public float? FillRatio { get; init; }
    public float? TriggerSeconds { get; init; }
    public TimerReading? Timer { get; init; }
    public MedicalRoomReading? MedicalRoom { get; init; }
    public LightReading? Light { get; init; }
    public bool? Connected { get; init; }
    public bool? Crafting { get; init; }
    public long? PilotIdentityId { get; init; }
    public bool? Occupied { get; init; }
    public ShipControllerReading? Controller { get; init; }
    public ThrusterReading? Thruster { get; init; }
    public SuspensionReading? Suspension { get; init; }
    public bool? Stockpile { get; init; }
    public bool? GasDischargeOnly { get; init; }
    public bool? Broadcast { get; init; }
    public float? DetectionRange { get; init; }
    public float? ThrustOverride { get; init; }
}

public sealed partial class ModContext
{
    public DeviceInfo? GetDevice(long id) =>
        WorldStopping.IsCancellationRequested ? null : BlockSystems.Describe(id,DeviceAccess.Current.GetValueOrDefault(id));
}

internal static class DeviceAccess
{
    internal static readonly ConcurrentDictionary<long,DeviceInfo> Current=new();
}
