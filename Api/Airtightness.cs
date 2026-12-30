namespace SE2ML;

public enum CellSeal { Unknown, Open, Solid, Door }
public enum RoomState { Unknown, Open, Sealed, Occupied, LimitReached }

/// <summary>Cell model for one grid. Path runs from the seed to the first outside cell when open.
/// AirCells is the full air volume only when the result is Sealed.</summary>
public sealed record RoomCheck(RoomState State,int AirCells,IReadOnlyList<GridCell> Path)
{
    public bool? Airtight => State switch { RoomState.Sealed=>true, RoomState.Open=>false, _=>null };
    public double? Liters => State==RoomState.Sealed ? AirCells*15.625 : null;
}

public sealed partial class ModContext
{
    /// <summary>Inspect a room on demand using 25 cm grid coordinates. A solid hull requires complete
    /// construction and a known seal. Unknown shapes cannot prove enclosure or provide a leak route.</summary>
    public RoomCheck CheckRoom(long gridId,GridCell seed,int maxCells=65536)
    {
        if(maxCells is <1 or >1_000_000) throw new ArgumentOutOfRangeException(nameof(maxCells));
        var token=WorldStopping;
        if(token.IsCancellationRequested || GetGrid(gridId) is not { } grid) return new(RoomState.Unknown,0,[]);
        var cells=new RoomCells();
        int count=0;
        foreach(var block in GetBlocks())
        {
            if(block.GridId!=gridId) continue;
            if(token.IsCancellationRequested || GetBlockGeometry(block.Id) is not { } shape ||
                shape.Occupied.IsDefaultOrEmpty || GetBlockCondition(block.Id) is not { } state)
                return new(RoomState.Unknown,0,[]);
            count++;
            var seal=BlockDefinitions.GetValueOrDefault(block.DefinitionId)?.Geometry?.Seal ?? CellSeal.Unknown;
            if(state.BuildProgress<1 || state.AbsoluteHealth<=0) seal=CellSeal.Open;
            if(seal==CellSeal.Door)
                seal=GetDevice(block.Id)?.Door switch
                {
                    { Motion:DoorMotion.Closed,OpenRatio:0 }=>CellSeal.Solid,
                    null=>CellSeal.Unknown, _=>CellSeal.Open
                };
            if(seal==CellSeal.Open) continue;
            foreach(var box in shape.Occupied)
            {
                if(!grid.Bounds.Contains(box.Min) || !grid.Bounds.Contains(box.Max))
                    return new(RoomState.Unknown,0,[]);
                if(!cells.Add(box,seal)) return new(RoomState.LimitReached,0,[]);
            }
        }
        if(count==0 || count!=grid.BlockCount) return new(RoomState.Unknown,0,[]);
        var result=cells.Flood(grid.Bounds,seed,maxCells,token);
        return !token.IsCancellationRequested && GetGrid(gridId) is { } last && last.BlockCount==count &&
            grid.Bounds==last.Bounds ? result : new(RoomState.Unknown,0,[]);
    }
}

internal sealed class RoomCells
{
    private static readonly GridCell[] steps=[new(1,0,0),new(-1,0,0),new(0,1,0),new(0,-1,0),new(0,0,1),new(0,0,-1)];
    // Index transformed boxes, not every occupied cell of every block on the ship.
    private readonly Dictionary<GridCell,List<(CellBounds Box,CellSeal Seal)>> chunks=[];
    private int entries;
    internal bool Add(CellBounds box,CellSeal seal)
    {
        if(!box.Contains(box.Min)) return false;
        for(int x=box.Min.X>>3;x<=box.Max.X>>3;x++)
        for(int y=box.Min.Y>>3;y<=box.Max.Y>>3;y++)
        for(int z=box.Min.Z>>3;z<=box.Max.Z>>3;z++)
        {
            if(++entries>1_000_000) return false;
            GridCell key=new(x,y,z);
            if(!chunks.TryGetValue(key,out var list)) chunks.Add(key,list=[]);
            list.Add((box,seal));
        }
        return true;
    }
    private CellSeal At(GridCell p)
    {
        if(chunks.TryGetValue(new(p.X>>3,p.Y>>3,p.Z>>3),out var list))
            foreach(var entry in list)
                if(entry.Box.Contains(p)) return entry.Seal;
        return CellSeal.Open;
    }
    internal RoomCheck Flood(CellBounds bounds,GridCell seed,int budget,CancellationToken token)
    {
        if(!bounds.Contains(seed)) return new(RoomState.Open,0,[seed]);
        var start=At(seed);
        if(start!=CellSeal.Open) return new(start==CellSeal.Solid ? RoomState.Occupied : RoomState.Unknown,0,[]);
        var seen=new Dictionary<GridCell,GridCell> { [seed]=seed };
        var queue=new Queue<GridCell>();
        queue.Enqueue(seed);
        bool uncertain=false;
        while(queue.TryDequeue(out var p))
        {
            if(token.IsCancellationRequested) return new(RoomState.Unknown,0,[]);
            foreach(var d in steps)
            {
                long x=(long)p.X+d.X,y=(long)p.Y+d.Y,z=(long)p.Z+d.Z;
                if(x is <int.MinValue or >int.MaxValue || y is <int.MinValue or >int.MaxValue ||
                    z is <int.MinValue or >int.MaxValue) return new(RoomState.Unknown,seen.Count,[]);
                GridCell next=new((int)x,(int)y,(int)z);
                if(!bounds.Contains(next))
                {
                    var path=new List<GridCell> { next };
                    for(var cell=p;;cell=seen[cell])
                    {
                        path.Add(cell);
                        if(cell==seed) break;
                    }
                    path.Reverse();
                    return new(RoomState.Open,seen.Count,path.AsReadOnly());
                }
                if(seen.ContainsKey(next)) continue;
                var wall=At(next);
                if(wall==CellSeal.Unknown) uncertain=true;
                if(wall!=CellSeal.Open) continue;
                if(seen.Count>=budget) return new(RoomState.LimitReached,seen.Count,[]);
                seen.Add(next,p);
                queue.Enqueue(next);
            }
        }
        return new(uncertain ? RoomState.Unknown : RoomState.Sealed,seen.Count,[]);
    }
}
