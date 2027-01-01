using System.Collections.Frozen;
using System.Collections.Immutable;

namespace SE2ML;

public sealed record StockBin(string Name,decimal Mass,decimal MassLimit,
    FrozenDictionary<Guid,decimal> Items,ImmutableArray<InventoryKey> Peers);

/// <summary>One grid at one simulation tick. Peers are reciprocal conveyor links, not item permissions.</summary>
public sealed class GridStock
{
    private readonly ModContext context;
    private readonly CancellationToken world;
    private readonly long revision;
    public bool IsCurrentGrid => !world.IsCancellationRequested && context.Revision(GridId)==revision;
    public long GridId { get; }
    public FrozenDictionary<InventoryKey,StockBin> Bins { get; }
    public FrozenDictionary<Guid,decimal> Totals { get; }

    internal GridStock(ModContext context,long gridId,CancellationToken world,InventoryInfo[] rows,long revision=0)
    {
        this.context=context;
        this.revision=revision;
        this.world=world;
        GridId=gridId;
        var links=rows.ToDictionary(i=>i.Key,i=>i.Connected.ToHashSet());
        Bins=rows.ToFrozenDictionary(i=>i.Key,i=>new StockBin(i.Block,i.Mass,i.MassLimit,
            i.Items.GroupBy(s=>s.Definition).ToFrozenDictionary(g=>g.Key,g=>g.Sum(s=>s.Amount)),
            links[i.Key].Where(k=>k!=i.Key && links.TryGetValue(k,out var back) && back.Contains(i.Key)).ToImmutableArray()));
        Totals=rows.SelectMany(i=>i.Items).GroupBy(s=>s.Definition)
            .ToFrozenDictionary(g=>g.Key,g=>g.Sum(s=>s.Amount));
    }

    /// <summary>Rechecks both item counts on the simulation thread. A stale snapshot moves nothing.</summary>
    public Task<RouteResult> TransferAsync(InventoryKey from,InventoryKey to,Guid item,decimal amount,
        bool preview=true,CancellationToken token=default) =>
        TransferCoreAsync(from,to,item,amount,false,preview,token);

    public Task<RouteResult> TransferConnectedAsync(InventoryKey from,InventoryKey to,Guid item,decimal amount,bool preview=true,CancellationToken token=default) =>
        TransferCoreAsync(from,to,item,amount,true,preview,token);

    internal async Task<RouteResult> TransferCoreAsync(InventoryKey from,InventoryKey to,Guid item,decimal amount,bool requirePath,
        bool preview=true,CancellationToken token=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        linked.Token.ThrowIfCancellationRequested();
        if(!IsCurrentGrid) return new(amount,preview,[new(to,0,"TopologyChanged")]);
        if(!Bins.TryGetValue(from,out var source) || !Bins.TryGetValue(to,out var target))
            throw new ArgumentException("Both inventories must belong to this scan.");
        var available=source.Items.GetValueOrDefault(item);
        if(amount<=0 || amount>available) throw new ArgumentOutOfRangeException(nameof(amount));
        return await context.RouteCoreAsync(from,[to],item,amount,preview,linked.Token,
            new(available,target.Items.GetValueOrDefault(item)),GridId,requirePath).ConfigureAwait(false);
    }
}

public sealed record GridResource(string Name,ResourceSupply Supply,ImmutableArray<long> UnderfedBlocks)
{
    public float Headroom => Supply.Available-Supply.Consumed;
    public float Shortfall => Math.Max(0,Supply.Requested-Supply.Consumed);
}

public sealed partial class ModContext
{
    public async Task<GridStock> ReadGridLogisticsAsync(long gridId,CancellationToken token=default)
    {
        var world=JobStopping;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        linked.Token.ThrowIfCancellationRequested();
        var scan=Volatile.Read(ref InventoryAccess.ScanGrid) ?? throw new InvalidOperationException("No native session");
        var revision=Revision(gridId);
        var rows=await scan(gridId,linked.Token).ConfigureAwait(false);
        linked.Token.ThrowIfCancellationRequested();
        return new(this,gridId,world,rows,revision);
    }

    /// <summary>Latest distributor samples. Electricity can span a group. Underfed IDs are local to this grid.</summary>
    public ImmutableArray<GridResource> GetGridResources(long gridId)
    {
        if(JobStopping.IsCancellationRequested) return [];
        var shortages=GetBlocks().Where(b=>b.GridId==gridId)
            .SelectMany(b=>GetResourceInputs(b.Id).Where(i=>i.Required>0 && !i.IsPowered)
                .Select(i=>(i.Resource,b.Id))).ToLookup(x=>x.Resource,x=>x.Id);
        return ResourceAccess.Supply.Where(p=>p.Key.Item1==gridId)
            .OrderBy(p=>p.Key.Item2,StringComparer.Ordinal)
            .Select(p=>new GridResource(p.Key.Item2,p.Value,shortages[p.Key.Item2].Distinct().ToImmutableArray()))
            .ToImmutableArray();
    }
}

public sealed record QueueTopUp(string Status,int Missing,QueueSnapshot? Queue);

public sealed partial class Block
{
    /// <summary>Top up active and waiting batches of one recipe. Concurrent edits require a fresh plan.</summary>
    public async Task<QueueTopUp> EnsureQueuedAsync(Guid recipe,int minimum,bool preview=true,CancellationToken token=default)
    {
        if(minimum is <1 or >100) throw new ArgumentOutOfRangeException(nameof(minimum));
        token.ThrowIfCancellationRequested();
        world.ThrowIfCancellationRequested();
        if(context.GetMachineRecipes(Id)?.Recipes.Contains(recipe)!=true)
            throw new ArgumentException("Unsupported recipe.",nameof(recipe));
        var before=await ReadQueueAsync(token).ConfigureAwait(false);
        if(before==null) return new("Unavailable",0,null);
        int missing=(int)Math.Max(0,minimum-before.CountBatches(recipe));
        if(missing==0) return new("Ready",0,before);
        if(preview) return new("Preview",missing,before);
        var after=await AppendAsync(before,recipe,missing,token).ConfigureAwait(false);
        return new(after==null?"Refused":"Appended",missing,after);
    }
}
