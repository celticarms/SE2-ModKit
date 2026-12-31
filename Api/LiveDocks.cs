using System.Collections.Immutable;

namespace SE2ML;

public sealed record DockChange(ConnectorPair Pair,bool Connected);

public sealed partial class ModContext
{
    internal static IEnumerable<DockChange> DockChanges(ImmutableArray<ConnectorPair> before,ImmutableArray<ConnectorPair> after)
    {
        foreach(var old in before.Except(after)) yield return new(old,false);
        foreach(var current in after.Except(before)) yield return new(current,true);
    }

    /// <summary>Report changes since subscription. A missing peer can also mean the grid left the index.</summary>
    public IDisposable WatchDocks(long factoryGrid,TimeSpan interval,Action<DockChange> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if(interval<TimeSpan.FromMilliseconds(250)) throw new ArgumentOutOfRangeException(nameof(interval));
        var previous=GetInboundDocks(factoryGrid);
        return Every(interval,ct=>{
            var current=GetInboundDocks(factoryGrid);
            foreach(var delta in DockChanges(previous,current))
            {
                ct.ThrowIfCancellationRequested();
                changed(delta);
            }
            previous=current;
            return Task.CompletedTask;
        });
    }

    /// <summary>Issue a request only for this peer. Confirm the outcome using GetConnectorPair or WatchDocks.</summary>
    public Task<bool> RequestDockAsync(long connector,long peer,bool connect,CancellationToken token=default)
    {
        if(connector<=0 || peer<=0 || connector==peer) throw new ArgumentException("Choose two distinct connector IDs.");
        return RequestTargetAsync(connector,connect?ConnectionCommand.Connect:ConnectionCommand.Disconnect,peer,token);
    }

    /// <summary>Validate the enabled conveyor graph through exactly the selected connector pair. Item filters still apply.</summary>
    public async Task<ConveyorPath?> FindDockPathAsync(ConnectorPair pair,InventoryKey source,InventoryKey destination,
        CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(pair);
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,token);
        linked.Token.ThrowIfCancellationRequested();
        if(GetConnectorPair(pair.LocalBlock)!=pair || Volatile.Read(ref ConveyorSearch.Find) is not {} find) return null;
        var result=await find(0,source,destination,pair,linked.Token).ConfigureAwait(false);
        return GetConnectorPair(pair.LocalBlock)==pair ? result : null;
    }
}
