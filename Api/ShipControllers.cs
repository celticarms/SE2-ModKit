namespace SE2ML;

/// <summary>Server-side ship state sampled at an installed controller. Linear input is grid-local.
/// Fields are absent if the installed block or grid does not expose the corresponding service.</summary>
public sealed record ShipControllerReading(bool CanControlShip,bool Parked,bool Dampeners,bool HasWheels)
{
    public float? AirDensity {get;init;}
    public WorldPoint? Movement { get; init; }
    public WorldPoint? Rotation { get; init; }
    public WorldPoint? NaturalGravity { get; init; }
    public WorldPoint? ArtificialGravity { get; init; }
    public float? TotalMass { get; init; }
    public float? BaseMass { get; init; }
}

/// <summary>Grid-local thrust direction and force in newtons. Effective capacity includes environmental derating.
/// CurrentForce is an estimate from directional grid demand or the individual override.</summary>
public sealed record ThrusterReading(GridCell Direction,float RatedForce,float? EffectiveForce,float? CurrentForce);

/// <summary>Wheel measurements in metres, radians and SI units. Stiffness and damping are
/// normalized settings. DynamicFriction is the tire material coefficient before terrain blending.</summary>
public sealed record SuspensionReading(bool Attached,bool ParkingEnabled,bool Parked,bool CanPark,
    float Stiffness,float Damping,float Radius,float MaxSteeringAngle,float SteeringSpeed,
    float Acceleration,float MaxTorque)
{
    public float? Extension { get; init; }
    public float? SteeringAngle { get; init; }
    public float? SpinSpeed { get; init; }
    public float? DynamicFriction { get; init; }
    public float? GridMass { get; init; }
    public int WheelCount { get; init; }

    /// <summary>Estimated fraction of rated torque required for the acceleration setting on level ground,
    /// assuming equal load on every wheel. SE2 adjusts actual motor torque dynamically.</summary>
    public float? LevelTorqueFraction => Attached && MaxTorque>0 && WheelCount>0 && GridMass is >0
        ? Math.Clamp(GridMass.Value*Acceleration*Radius/(WheelCount*MaxTorque),0,1) : null;
}

public sealed partial class ModContext
{
    public ShipControllerReading? GetShipController(long blockId) => GetDevice(blockId)?.Controller;
    public ThrusterReading? GetThruster(long blockId) => GetDevice(blockId)?.Thruster;
    public SuspensionReading? GetSuspension(long blockId) => GetDevice(blockId)?.Suspension;
}
