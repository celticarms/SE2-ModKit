namespace SE2ML;

/// <summary>A directed pair of connected blocks. Both peer identities are rechecked on transfer.</summary>
public sealed record ConnectorPair(long LocalBlock,long RemoteBlock,long LocalGrid,long RemoteGrid)
{
    internal static ConnectorPair? Match(ConnectionInfo? a,ConnectionInfo? b) =>
        a is { Kind:ConnectionKind.Connector,Attached:true } &&
        b is { Kind:ConnectionKind.Connector,Attached:true } &&
        a.OtherBlockId==b.BlockId && b.OtherBlockId==a.BlockId &&
        a.OtherGridId==b.GridId && b.OtherGridId==a.GridId && a.GridId!=b.GridId
            ? new(a.BlockId,b.BlockId,a.GridId,b.GridId) : null;
}

public sealed partial class ModContext
{
    public ConnectorPair? GetConnectorPair(long connectorId)
    {
        var local=GetConnection(connectorId);
        return local?.OtherBlockId is long remote ? ConnectorPair.Match(local,GetConnection(remote)) : null;
    }

    /// <summary>Only the selected docking pair may bridge these two grids. Never attaches or detaches hardware.</summary>
    public Task<RouteResult> RouteConnectorAsync(ConnectorPair pair,InventoryKey source,InventoryKey destination,
        Guid item,decimal amount,bool preview=true,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(pair);
        return RouteCoreAsync(source,[destination],item,amount,preview,token,null,null,true,null,pair);
    }
}
