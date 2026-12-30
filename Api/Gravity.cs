using System.Collections.Immutable;

namespace SE2ML;

public enum GravitySourceKind { Other, Planet, Block }

/// <summary>One raw generator field in metres per second squared. GravityTypes describes
/// receiver compatibility. EntityId may be absent for sources outside the entity index.</summary>
public sealed record GravitySource(GravitySourceKind Kind,long? EntityId,Guid Definition,string Shape,
    ImmutableArray<Guid> GravityTypes,WorldPoint Acceleration,bool? IsWorking);

/// <summary>Unfiltered world accelerations in m/s². A missing sample means at least one
/// generator could not be evaluated. Zero is a valid sample outside all fields.</summary>
public sealed record ShipGravity(WorldPoint Natural,WorldPoint Artificial)
{
    public WorldPoint Total => new(Natural.X+Artificial.X,Natural.Y+Artificial.Y,Natural.Z+Artificial.Z);
}

internal enum FieldShape { Sphere, Box, Cylinder }

// A point query can originate from the client thread. It must never wait for the server.
internal sealed record GravityField(bool Natural,FieldShape Shape,WorldPoint Origin,WorldPoint Up,WorldPoint Right,
    WorldPoint Backward,double Extent,double Acceleration,double ReferenceRadius,double Falloff)
{
    public WorldPoint Sample(WorldPoint position)
    {
        double x=Origin.X-position.X,y=Origin.Y-position.Y,z=Origin.Z-position.Z;
        double Dot(WorldPoint axis)=>x*axis.X+y*axis.Y+z*axis.Z;
        double radius=Math.Sqrt(x*x+y*y+z*z);
        if(Shape==FieldShape.Sphere ? radius>Extent :
            Math.Abs(Dot(Up))>Extent || Math.Abs(Dot(Right))>Extent || Math.Abs(Dot(Backward))>Extent) return default;
        double strength=Acceleration;
        if(Falloff==-1 && Extent>ReferenceRadius)
            strength*=Math.Clamp((Extent-radius)/(Extent-ReferenceRadius),0,1);
        else if(Falloff>0 && radius>0) strength*=Math.Pow(ReferenceRadius/radius,Falloff);
        if(Shape==FieldShape.Box) return new(-Up.X*strength,-Up.Y*strength,-Up.Z*strength);
        if(Shape==FieldShape.Cylinder)
        {
            double height=Dot(Up);
            x-=height*Up.X; y-=height*Up.Y; z-=height*Up.Z;
            radius=Math.Sqrt(x*x+y*y+z*z);
            if(radius>Extent) return default;
        }
        if(radius==0) return default;
        return new(x/radius*strength,y/radius*strength,z/radius*strength);
    }
}

internal sealed record GravitySnapshot(ImmutableArray<GravityField> Fields)
{
    internal ShipGravity At(WorldPoint position)
    {
        WorldPoint natural=default,artificial=default;
        foreach(var field in Fields)
        {
            var impact=field.Sample(position);
            ref var sum=ref (field.Natural ? ref natural : ref artificial);
            sum=new(sum.X+impact.X,sum.Y+impact.Y,sum.Z+impact.Z);
        }
        return new(natural,artificial);
    }
}

public sealed partial class ModContext
{
    /// <summary>Evaluate the latest generator snapshot at a world position, including only active fields.
    /// Unlike a particular rigid body, the sample does not apply receiver-specific filters.</summary>
    public ShipGravity? GetGravityAt(WorldPoint position)
    {
        if(!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z))
            throw new ArgumentOutOfRangeException(nameof(position));
        return WorldStopping.IsCancellationRequested ? null : Volatile.Read(ref GravityAccess.Current)?.At(position);
    }

    /// <summary>Sample the native field of each generator, including zero contributions.
    /// These values are before receiver filters or body-specific gravity multipliers.</summary>
    public async Task<ImmutableArray<GravitySource>> GetGravitySourcesAsync(WorldPoint position,
        CancellationToken cancellationToken=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(WorldStopping,cancellationToken);
        linked.Token.ThrowIfCancellationRequested();
        if(!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z))
            throw new ArgumentOutOfRangeException(nameof(position));
        var query=Volatile.Read(ref GravityAccess.Query) ??
            throw new NotSupportedException("Native gravity sampling is unavailable.");
        var result=await query(position,linked.Token).WaitAsync(linked.Token).ConfigureAwait(false);
        linked.Token.ThrowIfCancellationRequested();
        return result;
    }
}

internal static class GravityAccess
{
    internal static GravitySnapshot? Current;
    internal static Func<WorldPoint,CancellationToken,Task<ImmutableArray<GravitySource>>>? Query;
}
