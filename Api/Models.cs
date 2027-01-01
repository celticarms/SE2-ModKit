using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Local transform of a named server child. Bounds are available only with streamed model metadata.</summary>
public sealed record ModelSubpart(long Id,string Name,CameraMatrix LocalMatrix,BlockModelInfo? Model,
    ImmutableArray<ModelSubpart> Children);

public sealed record ModelMarker(string Name,string? Type,CameraMatrix Matrix)
{
    /// <summary>Metres relative to the model origin, including the authored pivot offset.</summary>
    public WorldPoint LocalPosition => new(Matrix.M41,Matrix.M42,Matrix.M43);
    /// <summary>Conveyor marker by native naming convention. Does not imply a connected inventory.</summary>
    public bool IsConveyorPort => Name.StartsWith("LargeConveyor_",StringComparison.OrdinalIgnoreCase) ||
        Name.StartsWith("SmallConveyor_",StringComparison.OrdinalIgnoreCase) ||
        Name.StartsWith("Conveyor_",StringComparison.OrdinalIgnoreCase) ||
        Name.StartsWith("ConveyorLarge_",StringComparison.OrdinalIgnoreCase) ||
        Name.StartsWith("ConveyorSmall_",StringComparison.OrdinalIgnoreCase) ||
        Name is "ConveyorTop01" or "ConveyorBottom01" or "ConveyorFront01" or "ConveyorBack01" ||
        Name is "ConveyorLeft" or "ConveyorRight" or "ConveyorTop" or "ConveyorBottom" or "ConveyorFront" or "ConveyorBack";
}
public sealed record ConstructionStage(float LowerBound,string? AssetName);
public sealed record BlockModelInfo(Guid DefinitionId,string AssetName,WorldPoint Min,WorldPoint Max,
    WorldPoint Center,double Radius,bool HasAssetBounds,ImmutableArray<ModelMarker> Dummies,
    ImmutableArray<ConstructionStage> Construction)
{
    public ImmutableArray<ModelMarker> ConveyorPorts => Dummies.IsDefaultOrEmpty ? [] :
        Dummies.Where(marker=>marker.IsConveyorPort).ToImmutableArray();
    public ModelMarker? FindAttachment(string name) => Dummies.IsDefaultOrEmpty ? null :
        Dummies.FirstOrDefault(marker=>string.Equals(marker.Name,name,StringComparison.OrdinalIgnoreCase));
}

public sealed partial class ModContext
{
    public ImmutableArray<ModelSubpart> GetBlockSubparts(long id) =>
        JobStopping.IsCancellationRequested || !ModelAccess.Children.TryGetValue(id,out var found) ? [] : found;

    /// <summary>Request a rigid local transform on a visual leaf of a locally controlled block.</summary>
    public async Task<bool> SetSubpartMatrixAsync(long blockId,long subpartId,CameraMatrix matrix,
        CancellationToken cancellationToken=default)
    {
        using var source=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancellationToken);
        source.Token.ThrowIfCancellationRequested();
        if(Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long identity } ||
            !OwnershipAccess.CanEdit(blockId) || Volatile.Read(ref ModelAccess.Move)==null ||
            !ModelAccess.Rigid(matrix) || !Contains(GetBlockSubparts(blockId))) return false;
        var move=Volatile.Read(ref ModelAccess.Move);
        return move!=null && await move(blockId,subpartId,identity,matrix,source.Token).ConfigureAwait(false);

        bool Contains(ImmutableArray<ModelSubpart> parts) => parts.Any(part=>
            part.Id==subpartId ? part.Children.IsEmpty : Contains(part.Children));
    }

    /// <summary>Local model data from the definition catalog or a block observed in this world.</summary>
    public BlockModelInfo? GetModelForDefinition(Guid definition) =>
        WorldStopping.IsCancellationRequested ? null : ModelAccess.ByDefinition.GetValueOrDefault(definition);
    public BlockModelInfo? GetBlockModel(long id) =>
        GetBlock(id) is { } block ? GetModelForDefinition(block.DefinitionId) : null;
}

internal static class ModelAccess
{
    internal static Func<long,long,long,CameraMatrix,CancellationToken,Task<bool>>? Move;
    internal static bool Rigid(CameraMatrix m)
    {
        static bool Unit(double x,double y,double z)=>Math.Abs(x*x+y*y+z*z-1)<1e-4;
        static bool Near(double a,double b)=>Math.Abs(a-b)<1e-4;
        return m.M14==0 && m.M24==0 && m.M34==0 && m.M44==1 &&
            float.IsFinite((float)m.M41) && float.IsFinite((float)m.M42) && float.IsFinite((float)m.M43) &&
            Unit(m.M11,m.M12,m.M13) && Unit(m.M21,m.M22,m.M23) &&
            Near(m.M11*m.M21+m.M12*m.M22+m.M13*m.M23,0) &&
            Near(m.M12*m.M23-m.M13*m.M22,m.M31) && Near(m.M13*m.M21-m.M11*m.M23,m.M32) &&
            Near(m.M11*m.M22-m.M12*m.M21,m.M33);
    }
    internal static readonly ConcurrentDictionary<long,ImmutableArray<ModelSubpart>> Children=new();
    internal static readonly ConcurrentDictionary<Guid,BlockModelInfo> ByDefinition=new();
}
