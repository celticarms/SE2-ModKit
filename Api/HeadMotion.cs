using System.Collections.Immutable;

namespace SE2ML;

/// <summary>World-space evidence from the same rays before and after a joint stroke.</summary>
public sealed record HeadRayChange(string Face,CollisionHit Before,CollisionHit? After)
{
    public bool Changed=>After==null || Math.Abs(After.Distance-Before.Distance)>.001;
}

public sealed class HeadCollisionSample
{
    internal HeadCollisionSample(Block axis,long peer,long grid,FaceProbe[] probes)
    {
        Axis=axis;
        HeadId=peer;
        GridId=grid;
        Rays=[..probes];
    }
    public Block Axis { get; }
    public long HeadId { get; }
    public long GridId { get; }
    public ImmutableArray<FaceProbe> Rays { get; }

    /// <summary>Recast in world coordinates. Also detects motion of the entire machine.</summary>
    public async Task<ImmutableArray<HeadRayChange>> CompareAsync(CancellationToken token=default)
    {
        void Check(){
            if(!Axis.Exists || Axis.Context.GetConnection(Axis.Id) is not {Attached:true} current ||
                current.OtherBlockId!=HeadId || current.OtherGridId!=GridId)
                throw new InvalidOperationException("The sampled mechanical head is no longer attached.");
        }
        token.ThrowIfCancellationRequested();
        Check();
        var result=ImmutableArray.CreateBuilder<HeadRayChange>();
        foreach(var ray in Rays){
            var hits=await Axis.Context.CastRayAsync(ray.Start,ray.End,token).ConfigureAwait(false);
            Check();
            result.Add(new(ray.Face,ray.Hit!,hits.FirstOrDefault(h=>h.EntityId==HeadId || h.EntityId==-GridId)));
        }
        return result.ToImmutable();
    }
}

public sealed partial class Block
{
    public async Task<HeadCollisionSample> CaptureHeadAsync(CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(!Exists || context.GetConnection(Id) is not {Attached:true,OtherBlockId:long peer,OtherGridId:long grid,
            Kind:ConnectionKind.Hinge or ConnectionKind.Piston})
            throw new InvalidOperationException("An indexed hinge, rotor or piston head is required.");
        var rays=await ProbeHeadAsync(token).ConfigureAwait(false);
        if(context.GetConnection(Id) is not {Attached:true} now || now.OtherBlockId!=peer || now.OtherGridId!=grid)
            throw new InvalidOperationException("Head changed while sampling.");
        return new(this,peer,grid,rays);
    }
}

/// <summary>Definition IDs for a generated mechanical base and its intended head.</summary>
public sealed record JointDefinition(Guid BaseId,Guid HeadId)
{
    public Block? GetHead(Block axis)
    {
        if(!axis.Exists || axis.Info.DefinitionId!=BaseId ||
            axis.Context.GetConnection(axis.Id) is not {Attached:true,OtherBlockId:long peer,OtherGridId:long grid,
                Kind:ConnectionKind.Hinge or ConnectionKind.Piston} ||
            axis.Context.GetBlock(peer) is not {} info || info.DefinitionId!=HeadId || info.GridId!=grid)return null;
        return new Block(axis.Context,info);
    }
}
