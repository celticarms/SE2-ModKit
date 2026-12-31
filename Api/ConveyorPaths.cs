using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Physical conveyor hops. Node IDs are local to this graph sample.</summary>
public sealed record ConveyorHop(int Node,long? BlockId,bool Filtered)
{
    public long GridId { get; init; }
}
public sealed record ConveyorPath(InventoryKey Source,InventoryKey Destination,ImmutableArray<ConveyorHop> Hops);
public sealed record InventoryBatch(long GridId,long BlockId,ImmutableArray<InventoryChange> Changes);
public sealed record LogisticsChange(long OriginalGridId,long ResultGridId,GridMergeEvidence? MergeEvidence)
{
    public bool IsSplit => MergeEvidence==null;
}

internal static class ConveyorSearch
{
    internal static Func<long,InventoryKey,InventoryKey,ConnectorPair?,CancellationToken,Task<ConveyorPath?>>? Find;

    internal static T[] Shortest<T>(T start,T end,Func<T,IEnumerable<T>> neighbors,CancellationToken token) where T:notnull
    {
        var previous=new Dictionary<T,T>{{start,start}};
        var pending=new Queue<T>();
        pending.Enqueue(start);
        while(pending.TryDequeue(out var node))
        {
            token.ThrowIfCancellationRequested();
            if(node.Equals(end))
            {
                var path=new List<T>{node};
                while(!node.Equals(start)) path.Add(node=previous[node]);
                path.Reverse();
                return path.ToArray();
            }
            foreach(var next in neighbors(node))
                if(previous.TryAdd(next,node)) pending.Enqueue(next);
        }
        return [];
    }
}

public sealed partial class ModContext
{
    /// <summary>Search enabled edges, including reciprocal links between loaded conveyor systems.</summary>
    public Task<ConveyorPath?> FindNetworkPathAsync(InventoryKey source,InventoryKey destination,
        CancellationToken token=default) => FindConveyorPathAsync(0,source,destination,token);

    public event Action<InventoryBatch>? InventoryBatchChanged;
    public event Action<LogisticsChange>? LogisticsChanged;
    internal void Publish(InventoryBatch batch) => NotifyEach(InventoryBatchChanged,batch,"Inventory batch");
    internal long Revision(long grid)=>session?.Revisions.GetValueOrDefault(grid)??-1;
    private void Invalidate(LogisticsChange change)
    {
        if(session is not {} scope) return;
        scope.Revisions.AddOrUpdate(change.OriginalGridId,1,(_,v)=>v+1);
        scope.Revisions.AddOrUpdate(change.ResultGridId,1,(_,v)=>v+1);
        NotifyEach(LogisticsChanged,change,"Logistics");
    }

    /// <summary>Shortest enabled physical path. Preview a transfer separately to check item restrictions.</summary>
    public async Task<ConveyorPath?> FindConveyorPathAsync(long gridId,InventoryKey source,InventoryKey destination,
        CancellationToken token=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,token);
        linked.Token.ThrowIfCancellationRequested();
        if(Volatile.Read(ref ConveyorSearch.Find) is not {} find) return null;
        return await find(gridId,source,destination,null,linked.Token).ConfigureAwait(false);
    }
}
