namespace SE2ML;

public sealed record DockReservation(long Port,long Peer,int Priority,long ExpiresAtTick);

internal static class DockQueue
{
    private sealed record Bid(long Port,int Priority,long Order);
    private sealed record Lease(DockReservation Value,CancellationToken World);
    private static readonly Dictionary<long,Lease> leases=[];
    private static readonly Dictionary<long,List<Bid>> queues=[];
    private static long order;

    internal static DockReservation? Current(long peer)
    {
        lock(leases)
        {
            if(!leases.TryGetValue(peer,out var lease))return null;
            if(!lease.World.IsCancellationRequested && lease.Value.ExpiresAtTick>Environment.TickCount64)return lease.Value;
            leases.Remove(peer);
            return null;
        }
    }

    internal static async Task<DockReservation> Request(long port,long peer,int priority,int seconds,CancellationToken world,CancellationToken ct)
    {
        if(priority is <0 or >100 || seconds is <1 or >300 || port<=0 || peer<=0 || port==peer)
            throw new ArgumentException("Choose distinct ports, priority 0–100 and a 1–300 second lease.");
        var bid=new Bid(port,priority,Interlocked.Increment(ref order));
        lock(leases)
        {
            if(!queues.TryGetValue(peer,out var line))queues.Add(peer,line=[]);
            line.Add(bid);
        }
        try
        {
            // Collect simultaneous requests for one short arbitration window.
            await Task.Delay(150,ct);
            long deadline=Environment.TickCount64+8000;
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                world.ThrowIfCancellationRequested();
                lock(leases)
                {
                    var owner=Current(peer);
                    if(owner?.Port==port || owner==null && queues[peer].OrderByDescending(x=>x.Priority).ThenBy(x=>x.Order).First()==bid)
                    {
                        var value=new DockReservation(port,peer,priority,Math.Max(owner?.ExpiresAtTick??0,Environment.TickCount64+seconds*1000L));
                        leases[peer]=new(value,world);
                        return value;
                    }
                }
                if(Environment.TickCount64>=deadline)throw new TimeoutException("Dock reserved by another ship.");
                await Task.Delay(100,ct);
            }
        }
        finally
        {
            lock(leases)
            {
                queues[peer].Remove(bid);
                if(queues[peer].Count==0)queues.Remove(peer);
            }
        }
    }
    internal static void Release(long port,long peer)
    {
        lock(leases)if(Current(peer)?.Port==port)leases.Remove(peer);
    }
}

public sealed partial class ModContext
{
    public DockReservation? GetDockReservation(long peer)=>DockQueue.Current(peer);
    public Task<DockReservation> ReserveDockAsync(long port,long peer,int priority,int seconds,CancellationToken ct=default)
    {
        if(!BlockSystems.CanEdit(this,port) || GetConnection(port) is not {Kind:ConnectionKind.Connector} local ||
           GetConnection(peer) is not {Kind:ConnectionKind.Connector,Attached:false} remote || local.GridId==remote.GridId ||
           GetGridOwnership(remote.GridId) is not {CanBuild:true} owner || owner.OwnerId!=Session?.LocalPlayerId)
            throw new InvalidOperationException("Choose an available owned dock on another grid.");
        return DockQueue.Request(port,peer,priority,seconds,WorldStopping,ct);
    }
    public void ReleaseDock(long port,long peer)
    {
        if(BlockSystems.CanEdit(this,port))DockQueue.Release(port,peer);
    }
}
