using System.Collections.Immutable;

namespace SE2ML;

public sealed record QueueSnapshot(long BlockId,MachineQueueEntry? Active,ImmutableArray<MachineQueueEntry> Waiting)
{
    public long CountBatches(Guid recipe) =>
        Waiting.Where(e=>e.Recipe==recipe).Sum(e=>(long)e.Batches) +
        (Active is {} a && a.Recipe==recipe ? a.Batches : 0);

    internal bool Matches(QueueSnapshot live) => BlockId==live.BlockId && Active==live.Active &&
        !Waiting.IsDefault && Waiting.SequenceEqual(live.Waiting);
}

internal sealed record QueueRequest(QueueSnapshot Expected,long Player,MachineQueueEntry? Append,int? Remove,StockGuard? Guard=null);
internal static partial class Operations
{
    internal static Func<long,QueueRequest?,CancellationToken,Task<QueueSnapshot?>>? Queue;
    internal static Func<long,long,bool,bool,CancellationToken,Task<bool>>? Hud;
    internal static Func<RouteRequest,CancellationToken,Task<RouteResult>>? Route;
}

public sealed partial class Block
{
    public Task<QueueSnapshot?> ReadQueueAsync(CancellationToken token=default) => QueueOperation(null,null,null,token);

    public Task<QueueSnapshot?> AppendAsync(QueueSnapshot expected,Guid recipe,int batches=1,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if(recipe==Guid.Empty || batches is <1 or >100) throw new ArgumentException("Specify a recipe and 1–100 batches.");
        return QueueOperation(expected,new(recipe,batches),null,token);
    }

    public Task<QueueSnapshot?> CancelWaitingAsync(QueueSnapshot expected,int index,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if(expected.Waiting.IsDefault || (uint)index>=(uint)expected.Waiting.Length) throw new ArgumentOutOfRangeException(nameof(index));
        return QueueOperation(expected,null,index,token);
    }

    private async Task<QueueSnapshot?> QueueOperation(QueueSnapshot? expected,MachineQueueEntry? append,int? remove,CancellationToken token,StockGuard? guard=null)
    {
        if(!Exists || Volatile.Read(ref Operations.Queue) is not {} run) return null;
        QueueRequest? request=null;
        if(expected!=null)
        {
            if(expected.BlockId!=Id || !CanEditProperties || context.Session?.LocalPlayerId is not long viewer) return null;
            request=new(expected,viewer,append,remove,guard);
        }
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        return await run(Id,request,linked.Token).ConfigureAwait(false);
    }

    public async Task<bool> TrySetHudAsync(bool expected,bool visible,CancellationToken token=default)
    {
        if(!CanEditProperties || context.Session?.LocalPlayerId is not long player ||
            Volatile.Read(ref Operations.Hud) is not {} write) return false;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        return await write(Id,player,expected,visible,linked.Token).ConfigureAwait(false);
    }

    public Task<bool> TrySetLightAsync(LightChange change,CancellationToken token=default) =>
        Exists ? context.SetLightAsync(Id,change,token) : Task.FromResult(false);
    public Task<bool> TrySetStockpileAsync(bool enabled,CancellationToken token=default) =>
        CanEditProperties ? context.SetGasTankStockpileAsync(Id,enabled,token) : Task.FromResult(false);
    public Task<bool> TrySetAntennaAsync(string text,bool visible,CancellationToken token=default) =>
        CanEditProperties ? context.SetAntennaHudAsync(Id,text,visible,token) : Task.FromResult(false);
}

public sealed record RouteStep(InventoryKey Destination,decimal Moved,string Status)
{
    public decimal MassLimitedAmount { get; init; }
    internal static decimal Fit(decimal left,decimal free,decimal mass,bool divisible)
    {
        if(mass<=0) return left;
        var fit=Math.Min(left,Math.Max(0,free)/mass);
        return divisible ? fit : decimal.Floor(fit);
    }
}
public sealed record RouteResult(decimal Requested,bool Preview,ImmutableArray<RouteStep> Steps)
{
    public decimal Moved => Steps.Sum(s=>s.Moved);
    public decimal Remaining => Requested-Moved;
}

internal sealed record RouteRequest(InventoryKey Source,ImmutableArray<InventoryKey> Targets,
    Guid Item,decimal Amount,bool Preview,long Player,InventoryCounts? Expected=null,long? GridId=null,bool RequirePath=false,InventoryReservation? Claim=null,ConnectorPair? Dock=null);

public sealed partial class ModContext
{
    public Task<RouteResult> RouteAsync(InventoryKey source,IEnumerable<InventoryKey> destinations,
        Guid item,decimal amount,bool preview=true,CancellationToken token=default)
    {
        return RouteCoreAsync(source,destinations,item,amount,preview,token,null);
    }

    internal async Task<RouteResult> RouteCoreAsync(InventoryKey source,IEnumerable<InventoryKey> destinations,
        Guid item,decimal amount,bool preview,CancellationToken token,InventoryCounts? expected,long? gridId=null,bool requirePath=false,InventoryReservation? claim=null,ConnectorPair? dock=null)
    {
        ArgumentNullException.ThrowIfNull(destinations);
        var targets=destinations.Take(65).ToImmutableArray();
        if(targets.Length is 0 or >64 || targets.Distinct().Count()!=targets.Length ||
            targets.Any(t=>t.BlockId==source.BlockId) || item==Guid.Empty || amount<=0)
            throw new ArgumentException("Choose 1–64 distinct destinations on other blocks and a positive item quantity.");
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,token);
        linked.Token.ThrowIfCancellationRequested();
        if(Session is not { HasServerAuthority:true,LocalOnly:true,LocalPlayerId:long player } ||
            Block(source.BlockId)?.CanEditProperties!=true || Volatile.Read(ref Operations.Route) is not {} route)
            throw new InvalidOperationException("Routing requires an editable local source.");
        return await route(new(source,targets,item,amount,preview,player,expected,gridId,requirePath,claim,dock),linked.Token).ConfigureAwait(false);
    }
}
