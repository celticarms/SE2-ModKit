using System.Collections.Immutable;

namespace SE2ML;

public sealed record ProjectedBlock(Guid DefinitionId,CellBounds Bounds,BlockGeometry Geometry,string? PlacementResult);

/// <summary>One native projection root attached to a grid. SE2 stores the remaining plan only.
/// The original blueprint size is not available. Placement results use the local identity.</summary>
public sealed record GridProjection(long Id,long GridId,GridInfo Preview,ImmutableArray<ProjectedBlock> Blocks);

public sealed partial class ModContext
{
    public ImmutableArray<GridProjection> GetGridProjections(long? gridId=null)
    {
        if(JobStopping.IsCancellationRequested) return [];
        var snapshot=Volatile.Read(ref ProjectionAccess.Current);
        return snapshot.Values.Where(p=>!gridId.HasValue || p.GridId==gridId).OrderBy(p=>p.Id).ToImmutableArray();
    }

    public GridProjection? GetProjection(long id) => JobStopping.IsCancellationRequested ? null :
        Volatile.Read(ref ProjectionAccess.Current).GetValueOrDefault(id);
}

internal static class ProjectionAccess
{
    internal static ImmutableDictionary<long,GridProjection> Current=ImmutableDictionary<long,GridProjection>.Empty;
    internal static void Clear()=>Volatile.Write(ref Current,ImmutableDictionary<long,GridProjection>.Empty);
}
