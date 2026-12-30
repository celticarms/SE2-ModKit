namespace SE2ML;

public enum RigidBodyMotion { Static, Kinematic, Dynamic }

/// <summary>Read-only SE2 body sample. Velocities use metres/second and radians/second.
/// Mass in kilograms and the centre of mass are nullable where SE2 omits mass properties.</summary>
public sealed record PhysicsInfo(RigidBodyMotion Motion,bool IsActive,bool? HasBody,float? Mass,
    WorldPoint? CenterOfMassLocal,WorldPoint? CenterOfMassWorld,
    WorldPoint LinearVelocity,WorldPoint AngularVelocity,WorldPoint LinearVelocityLocal,WorldPoint AngularVelocityLocal)
{
    /// <summary>SE2 grid mass with inventory and other dynamic contributions, when available.</summary>
    public float? TotalMass { get; init; }
    /// <summary>Estimated hull mass excluding inventory, passengers and other dynamic contributions.</summary>
    public float? BaseMass { get; init; }
    /// <summary>Acceleration over successive native world-time samples. A first sample is insufficient.</summary>
    public WorldPoint? LinearAcceleration { get; init; }
    /// <summary>Native accumulated gravity when this body supplies a receiver.</summary>
    public WorldPoint? Gravity { get; init; }
    public bool IsStatic => Motion==RigidBodyMotion.Static;
    public double Speed => Math.Sqrt(LinearVelocity.X*LinearVelocity.X+
        LinearVelocity.Y*LinearVelocity.Y+LinearVelocity.Z*LinearVelocity.Z);

    /// <summary>World velocity at a world position, including the contribution from rotation.</summary>
    public WorldPoint GetVelocityAtPoint(WorldPoint position)
    {
        var w=AngularVelocity;
        if(w==default) return LinearVelocity;
        var center=CenterOfMassWorld ?? throw new InvalidOperationException("The body has no centre of mass sample.");
        double x=position.X-center.X,y=position.Y-center.Y,z=position.Z-center.Z;
        return new(LinearVelocity.X+w.Y*z-w.Z*y,LinearVelocity.Y+w.Z*x-w.X*z,LinearVelocity.Z+w.X*y-w.Y*x);
    }
}

public sealed partial record GridInfo
{
    public PhysicsInfo? Physics { get; init; }
}

public sealed partial record CharacterInfo
{
    public PhysicsInfo? Physics { get; init; }
}

public sealed partial class ModContext
{
    /// <summary>Use the entity ID of a grid, a block on that grid, or the current local character.
    /// A block shares the body's mass and centre with its whole grid.</summary>
    public PhysicsInfo? GetPhysics(long entityId)
    {
        if(WorldStopping.IsCancellationRequested || entityId is 0 or long.MinValue) return null;
        if(GetFloatingObject(entityId) is { } drop) return drop.Physics;
        if(entityId>0) return GetBlock(entityId) is { } block ? GetGrid(block.GridId)?.Physics : null;
        if(Character is { } person && person.EntityId==entityId) return person.Physics;
        return GetGrid(-entityId)?.Physics;
    }
}

public enum GridForceKind { WorldImpulse, WorldForce, BodyForce }

/// <summary>World impulse is in N·s and angular impulse in N·m·s. Forces in N and torques in N·m
/// act over one native simulation step. The optional point is always in world metres.</summary>
public readonly record struct GridForce(long GridId,GridForceKind Kind,WorldPoint Linear,WorldPoint Angular=default,
    WorldPoint? At=null,bool ActiveOnly=false,float? MaxSpeed=null);

internal static class PhysicsAccess
{
    internal static Func<GridForce,long,CancellationToken,Task<bool>>? Apply;

    internal static WorldPoint? Difference(WorldPoint previous,WorldPoint current,TimeSpan interval)
    {
        var seconds=interval.TotalSeconds;
        return seconds>0 ? new((current.X-previous.X)/seconds,(current.Y-previous.Y)/seconds,
            (current.Z-previous.Z)/seconds) : null;
    }
}

public sealed partial class ModContext
{
    /// <summary>Request a local owned dynamic grid impulse or one-step force using the positive grid ID.
    /// Returns false for unavailable bodies, denied authority or an exceeded speed limit.</summary>
    public async Task<bool> ApplyGridForceAsync(GridForce force,CancellationToken cancellationToken=default)
    {
        static bool Finite(WorldPoint p)=>float.IsFinite((float)p.X) && float.IsFinite((float)p.Y) && float.IsFinite((float)p.Z);
        if(force.GridId<=0 || !Enum.IsDefined(force.Kind) || !Finite(force.Linear) || !Finite(force.Angular) ||
            (force.At is { } at && !Finite(at)) || force.MaxSpeed is float limit && (!float.IsFinite(limit) || limit<0))
            throw new ArgumentOutOfRangeException(nameof(force));
        cancellationToken.ThrowIfCancellationRequested();
        if(Stopping.IsCancellationRequested || WorldStopping.IsCancellationRequested ||
            Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long player } || player==0 ||
            GetGridOwnership(force.GridId) is not { CanBuild:true } owner || owner.ViewerId!=player || owner.OwnerId!=player ||
            GetGrid(force.GridId)?.Physics is not { Motion:RigidBodyMotion.Dynamic,HasBody:true } body ||
            (force.ActiveOnly && !body.IsActive)) return false;
        var apply=Volatile.Read(ref PhysicsAccess.Apply) ?? throw new NotSupportedException("Grid physics is unavailable.");
        using var token=CancellationTokenSource.CreateLinkedTokenSource(Stopping,WorldStopping,cancellationToken);
        return await apply(force,player,token.Token).ConfigureAwait(false);
    }
}
