using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Inclusive bounds in SE2 grid cells. A block can occupy several disjoint groups.</summary>
public readonly record struct CellBounds(GridCell Min,GridCell Max)
{
    /// <summary>Inclusive grid envelope in metres, including any gaps between occupied groups.</summary>
    public WorldPoint SizeMetres => new(((double)Max.X-Min.X+1)*GridInfo.CellSize,
        ((double)Max.Y-Min.Y+1)*GridInfo.CellSize,((double)Max.Z-Min.Z+1)*GridInfo.CellSize);

    public bool Contains(GridCell p) => p.X>=Min.X && p.X<=Max.X && p.Y>=Min.Y && p.Y<=Max.Y &&
        p.Z>=Min.Z && p.Z<=Max.Z;
}

public readonly record struct BlockCondition(float BuildProgress,float HealthIntegrity,float AbsoluteHealth);

public readonly record struct BlockIntegrityChange(long BlockId,BlockCondition Before,BlockCondition After);

public sealed record BlockGeometry(GridCell Forward,GridCell Up,ImmutableArray<CellBounds> Occupied);

/// <summary>Signed SE2 cell coordinates of enabled mirror planes. Null means that axis is off.</summary>
public readonly record struct GridSymmetry(int? X,int? Y,int? Z)
{
    public GridCell Mirror(GridCell cell,bool x=true,bool y=true,bool z=true)
    {
        static int Axis(int p,int? plane) => plane is int a ? checked((int)(2L*a-p)) : p;
        return new(Axis(cell.X,x?X:null),Axis(cell.Y,y?Y:null),Axis(cell.Z,z?Z:null));
    }
}

/// <summary>One server sample of a grid's world transform and cell bounds. Id is the grid index.</summary>
public sealed partial record GridInfo(long Id,string Name,CellBounds Bounds,int BlockCount,bool? IsStatic,
    WorldPoint Origin,WorldPoint Right,WorldPoint Up,WorldPoint Backward)
{
    public GridSymmetry Symmetry { get; init; }
    public long EntityId => -Id;
    public const double CellSize=.25;
    public WorldPoint CellToWorld(GridCell cell) => CellToWorld(cell.X,cell.Y,cell.Z);
    public WorldPoint CellToWorld(double x,double y,double z) => new(
        Origin.X+CellSize*(x*Right.X+y*Up.X+z*Backward.X),
        Origin.Y+CellSize*(x*Right.Y+y*Up.Y+z*Backward.Y),
        Origin.Z+CellSize*(x*Right.Z+y*Up.Z+z*Backward.Z));
    public GridCell WorldToCell(WorldPoint p)
    {
        int Along(WorldPoint axis) => checked((int)Math.Round(((p.X-Origin.X)*axis.X+
            (p.Y-Origin.Y)*axis.Y+(p.Z-Origin.Z)*axis.Z)/CellSize,MidpointRounding.AwayFromZero));
        return new(Along(Right),Along(Up),Along(Backward));
    }
}

/// <summary>Session-local entity. Grid IDs are negative in this namespace. Block IDs retain their existing value.</summary>
public sealed record EntityInfo(long EntityId,long GridId,string Name,GridInfo? Grid,BlockInfo? Block,
    BlockGeometry? Geometry,DeviceInfo? Device)
{
    public PlanetInfo? Planet { get; init; }
    public CharacterInfo? Character { get; init; }
    public EquippedToolInfo? EquippedTool { get; init; }
    public bool IsGrid => Block==null && Planet==null && Character==null && EquippedTool==null;
    public WorldPoint? Position => Block==null ? Planet?.Center ?? Character?.Position ?? EquippedTool?.Position ?? Grid?.Origin : Block.Properties is { } p ?
        Grid?.CellToWorld(((double)p.Min.X+p.Max.X)/2,((double)p.Min.Y+p.Max.Y)/2,((double)p.Min.Z+p.Max.Z)/2) : null;
}

public sealed partial class ModContext
{
    /// <summary>Pass BlockInfo.GridId. Transform information requires the native server host.</summary>
    public GridInfo? GetGrid(long gridId) => WorldStopping.IsCancellationRequested ? null :
        EntityAccess.Grids.GetValueOrDefault(gridId);
    public BlockGeometry? GetBlockGeometry(long id) => WorldStopping.IsCancellationRequested ? null :
        EntityAccess.Geometry.GetValueOrDefault(id);

    /// <summary>Net change per server sample. Placement and removal use separate events.</summary>
    public event Action<BlockIntegrityChange>? BlockIntegrityChanged;
    internal void Publish(BlockIntegrityChange change)
    {
        if(change.Before!=change.After && !WorldStopping.IsCancellationRequested)
            NotifyEach(BlockIntegrityChanged,change,"Block integrity");
    }

    public BlockCondition? GetBlockCondition(long id)
    {
        if(WorldStopping.IsCancellationRequested) return null;
        if(EntityAccess.Conditions.TryGetValue(id,out var value)) return value;
        return GetBlock(id)?.Properties is { } p ? new(p.BuildProgress,p.HealthIntegrity,p.AbsoluteHealth) : null;
    }

    private EntityInfo DescribeBlock(BlockInfo block)
    {
        var device=GetDevice(block.Id);
        return new(block.Id,block.GridId,device?.Name ?? block.Properties?.Name ?? block.ComponentType,
            GetGrid(block.GridId),block,GetBlockGeometry(block.Id),device);
    }
    private EntityInfo DescribeGrid(long id, string? fallback)
    {
        var grid=GetGrid(id);
        return new(-id,id,grid?.Name ?? fallback ?? $"Grid {id}",grid,null,null,null);
    }

    private static EntityInfo DescribePlanet(PlanetInfo planet) =>
        new(planet.EntityId,0,planet.Name,null,null,null,null){ Planet=planet };

    public EntityInfo? GetEntity(long entityId)
    {
        if(WorldStopping.IsCancellationRequested || entityId is 0 or long.MinValue) return null;
        if(Character is { } person && person.EntityId==entityId) return DescribeCharacter(person);
        if(EquippedTool is { } tool && tool.EntityId==entityId) return DescribeTool(tool);
        if(entityId>0) return GetBlock(entityId) is { } block ? DescribeBlock(block) : null;
        if(entityId <= long.MinValue+int.MaxValue)
        {
            int index=checked((int)(entityId-long.MinValue-1));
            var planets=Planets;
            return index<planets.Length && planets[index].EntityId==entityId ? DescribePlanet(planets[index]) : null;
        }
        long id=-entityId;
        if(GetGrid(id) is { } grid) return DescribeGrid(id,grid.Name);
        return GetBlocks().FirstOrDefault(b=>b.GridId==id) is { } example ? DescribeGrid(id,example.GridName) : null;
    }

    public IEnumerable<EntityInfo> GetEntities(bool includeBlocks=true)
    {
        var token=WorldStopping;
        if(token.IsCancellationRequested) yield break;
        if(Character is { } person)
        {
            yield return DescribeCharacter(person);
            if(!token.IsCancellationRequested && person.EquippedTool is { } tool) yield return DescribeTool(tool);
        }
        foreach(var planet in Planets)
        {
            if(token.IsCancellationRequested) yield break;
            yield return DescribePlanet(planet);
        }
        var seen=new HashSet<long>();
        foreach(var block in GetBlocks())
        {
            if(token.IsCancellationRequested) yield break;
            if(seen.Add(block.GridId)) yield return DescribeGrid(block.GridId,block.GridName);
            if(includeBlocks && !token.IsCancellationRequested) yield return DescribeBlock(block);
        }
    }
}

internal static class EntityAccess
{
    internal static readonly ConcurrentDictionary<long,GridInfo> Grids=new();
    internal static readonly ConcurrentDictionary<long,BlockGeometry> Geometry=new();
    internal static readonly ConcurrentDictionary<long,BlockCondition> Conditions=new();
    internal static void Clear() { Grids.Clear(); Geometry.Clear(); Conditions.Clear(); }
}
