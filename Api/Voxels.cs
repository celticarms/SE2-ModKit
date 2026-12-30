using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Storage coordinates are measured in voxels. Id is a session-local map handle.
/// PlanetId links to the world planet catalogue when the storage represents a planet.</summary>
public sealed record VoxelMapInfo(long Id,Guid? PlanetId,string Name,GridCell Size,float VoxelSize,
    WorldPoint Origin,WorldPoint Right,WorldPoint Up,WorldPoint Backward)
{
    public VoxelGeneratorInfo? Generator { get; init; }
    public WorldPoint ToWorld(double x,double y,double z) => new(
        Origin.X+VoxelSize*(x*Right.X+y*Up.X+z*Backward.X),
        Origin.Y+VoxelSize*(x*Right.Y+y*Up.Y+z*Backward.Y),
        Origin.Z+VoxelSize*(x*Right.Z+y*Up.Z+z*Backward.Z));
    public WorldPoint ToStorage(WorldPoint position)
    {
        double Axis(WorldPoint axis) => ((position.X-Origin.X)*axis.X+
            (position.Y-Origin.Y)*axis.Y+(position.Z-Origin.Z)*axis.Z)/VoxelSize;
        return new(Axis(Right),Axis(Up),Axis(Backward));
    }
    public GridCell ToCell(WorldPoint position)
    {
        var p=ToStorage(position);
        return new(checked((int)Math.Floor(p.X)),checked((int)Math.Floor(p.Y)),checked((int)Math.Floor(p.Z)));
    }
}

/// <summary>Where a material is permitted to occur across installed generator definitions.</summary>
[Flags]
public enum VoxelSource { None=0,AsteroidSurface=1,AsteroidDeposit=2,PlanetDeposit=4,PlanetBoulder=8 }
public sealed record VoxelMaterialInfo(byte Index,Guid Id,string Subtype,string Name,Guid? YieldItem,float? YieldPerMetre)
{
    public VoxelSource Sources { get; init; }
    public int MaxAsteroidWeight { get; init; }
    public Guid? PhysicsMaterialId { get; init; }
    public TimeSpan? DrillTime { get; init; }
    public bool Harvestable => YieldItem.HasValue && YieldPerMetre>0;
}
public sealed record VoxelLayer(string Material,float Depth);
public sealed record VoxelLayerGroup(byte Key,ImmutableArray<ImmutableArray<VoxelLayer>> Rules);
public sealed record VoxelGeneratorInfo(Guid Id,string Subtype,string Name,string? DefaultMaterial,
    ImmutableArray<string> OreMaterials,ImmutableArray<VoxelLayerGroup> MaterialGroups);
/// <summary>Storage intersection distances in metres from the start of the segment. Precision depends on the storage.</summary>
public sealed record VoxelLineHit(WorldPoint Point,double EntryDistance,double ExitDistance);
public sealed record VoxelTerrainPoint(WorldPoint Surface,WorldPoint Normal,byte? Material);
public readonly record struct VoxelCell(byte Content,byte Material);

/// <summary>Inclusive voxel range in the requested LOD. Data is ordered with X advancing fastest.</summary>
public sealed record VoxelRegion(GridCell Min,GridCell Max,int Lod,ImmutableArray<VoxelCell> Cells)
{
    public VoxelCell this[int x,int y,int z] => x<Min.X || y<Min.Y || z<Min.Z || x>Max.X || y>Max.Y || z>Max.Z
        ? throw new ArgumentOutOfRangeException(nameof(x))
        : Cells[((z-Min.Z)*(Max.Y-Min.Y+1)+y-Min.Y)*(Max.X-Min.X+1)+x-Min.X];
}

internal sealed record VoxelCatalog(ImmutableArray<VoxelMapInfo> Maps,ImmutableArray<VoxelMaterialInfo> Materials)
{
    internal static readonly VoxelCatalog Empty=new([],[]);
}

internal static class VoxelAccess
{
    internal static volatile VoxelCatalog Current=VoxelCatalog.Empty;
    internal static Func<long,GridCell,GridCell,int,bool,CancellationToken,Task<VoxelRegion>>? Read;
    internal static Func<Guid,WorldPoint,VoxelTerrainPoint?>? Surface;
    internal static Func<long,Action,bool>? Pin;
    internal static Func<long,WorldPoint,WorldPoint,VoxelLineHit?>? Intersect;
}

public sealed partial class ModContext
{
    public ImmutableArray<VoxelMapInfo> VoxelMaps => WorldStopping.IsCancellationRequested ? [] : VoxelAccess.Current.Maps;
    public ImmutableArray<VoxelMaterialInfo> VoxelMaterials => WorldStopping.IsCancellationRequested ? [] : VoxelAccess.Current.Materials;

    /// <summary>Hold a native reference for the duration of a synchronous callback. False means it did not run.</summary>
    public bool TryPinVoxels(long mapId,Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var token=WorldStopping;
        return !token.IsCancellationRequested && VoxelMaps.Any(m=>m.Id==mapId) &&
            Volatile.Read(ref VoxelAccess.Pin)?.Invoke(mapId,()=>{ token.ThrowIfCancellationRequested(); action(); })==true;
    }

    /// <summary>Test a finite segment against native voxel storage, including edits. No physics body is required.</summary>
    public VoxelLineHit? IntersectVoxels(long mapId,WorldPoint from,WorldPoint to)
    {
        static bool Valid(WorldPoint p)=>double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);
        if(!Valid(from) || !Valid(to)) throw new ArgumentOutOfRangeException(nameof(from));
        if(WorldStopping.IsCancellationRequested || from==to || !VoxelMaps.Any(m=>m.Id==mapId)) return null;
        return Volatile.Read(ref VoxelAccess.Intersect)?.Invoke(mapId,from,to);
    }

    /// <summary>Generated radial planet surface. This does not include excavations or other voxel edits.</summary>
    public VoxelTerrainPoint? GetPlanetSurface(Guid planetId,WorldPoint position)
    {
        if(WorldStopping.IsCancellationRequested) return null;
        if(!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z))
            throw new ArgumentOutOfRangeException(nameof(position));
        return Volatile.Read(ref VoxelAccess.Surface)?.Invoke(planetId,position);
    }

    /// <summary>Read actual content and material bytes on the simulation thread. Maximum 262144 cells per request.</summary>
    public async Task<VoxelRegion> ReadVoxelsAsync(long mapId,GridCell min,GridCell max,int lod=0,
        CancellationToken cancellationToken=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(WorldStopping,cancellationToken);
        var result=await RequestVoxels(mapId,min,max,lod,true,linked.Token).WaitAsync(linked.Token).ConfigureAwait(false);
        linked.Token.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Immediate read for simulation-thread callers or inside a supported pin. Never waits for a thread switch.</summary>
    public VoxelRegion ReadVoxels(long mapId,GridCell min,GridCell max,int lod=0) =>
        RequestVoxels(mapId,min,max,lod,false,WorldStopping).GetAwaiter().GetResult();

    private Task<VoxelRegion> RequestVoxels(long id,GridCell min,GridCell max,int lod,bool dispatch,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(lod is <0 or >15) throw new ArgumentOutOfRangeException(nameof(lod));
        var map=VoxelMaps.FirstOrDefault(m=>m.Id==id) ?? throw new InvalidOperationException("Voxel map unavailable.");
        bool Valid(int a,int b,int size) => a>=0 && b>=a && b<=(size-1)>>lod;
        if(!Valid(min.X,max.X,map.Size.X) || !Valid(min.Y,max.Y,map.Size.Y) || !Valid(min.Z,max.Z,map.Size.Z))
            throw new ArgumentOutOfRangeException(nameof(max),"Expected inclusive coordinates within the specified LOD.");
        long plane=(long)(max.X-min.X+1)*(max.Y-min.Y+1);
        if(plane>262144 || plane*(max.Z-min.Z+1)>262144) throw new ArgumentOutOfRangeException(nameof(max),"Voxel range exceeds 262144 cells.");
        var read=Volatile.Read(ref VoxelAccess.Read) ?? throw new NotSupportedException("No native voxel storage.");
        return read(id,min,max,lod,dispatch,token);
    }
}
