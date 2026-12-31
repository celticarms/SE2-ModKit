namespace SE2ML;

/// <summary>Cooperative claim on existing source stock. Dispose to release the unused balance.</summary>
public sealed class InventoryReservation : IDisposable
{
    private static readonly List<InventoryReservation> claims=[];
    private static readonly object gate=new();
    internal static Func<InventoryReservation,long,CancellationToken,Task<bool>>? Reserve;
    private readonly ModContext context;
    private readonly CancellationToken world;
    private readonly long expires;
    private decimal balance;
    public InventoryKey Source { get; }
    public Guid Item { get; }
    private bool Active => balance>0 && !world.IsCancellationRequested && Environment.TickCount64<expires;
    public decimal Remaining { get { lock(gate) return Active ? balance : 0; } }

    internal InventoryReservation(ModContext context,InventoryKey source,Guid item,decimal amount,
        TimeSpan duration,CancellationToken world)
    {
        this.context=context;
        Source=source;
        Item=item;
        balance=amount;
        expires=Environment.TickCount64+(long)duration.TotalMilliseconds;
        this.world=world;
    }

    internal static void Prune()
    {
        lock(gate) claims.RemoveAll(c=>!c.Active);
    }

    internal bool Acquire(decimal available)
    {
        lock(gate)
        {
            claims.RemoveAll(c=>!c.Active);
            if(!Active || claims.Contains(this) ||
                claims.Where(c=>c.Source==Source && c.Item==Item).Sum(c=>c.balance)>available-balance) return false;
            claims.Add(this);
            return true;
        }
    }

    // Called only on the simulation thread, immediately before routing.
    internal static bool Allows(RouteRequest request,decimal available)
    {
        lock(gate)
        {
            claims.RemoveAll(c=>!c.Active);
            var own=request.Claim;
            if(own!=null && (!claims.Contains(own) || own.Source!=request.Source || own.Item!=request.Item ||
                own.balance<request.Amount)) return false;
            var held=claims.Where(c=>c!=own && c.Source==request.Source && c.Item==request.Item).Sum(c=>c.balance);
            return held<=available-request.Amount;
        }
    }

    internal void Spend(decimal moved)
    {
        lock(gate) balance=Math.Max(0,balance-moved);
    }

    public async Task<RouteResult> TransferAsync(InventoryKey destination,decimal amount,bool preview=true,
        bool requirePhysicalPath=true,CancellationToken token=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        linked.Token.ThrowIfCancellationRequested();
        return await context.RouteCoreAsync(Source,[destination],Item,amount,preview,linked.Token,
            null,null,requirePhysicalPath,this).ConfigureAwait(false);
    }

    public void Dispose()
    {
        lock(gate) { balance=0; claims.Remove(this); }
    }
}

public sealed partial class ModContext
{
    public async Task<InventoryReservation?> ReserveInventoryAsync(InventoryKey source,Guid item,decimal amount,
        TimeSpan duration,CancellationToken token=default)
    {
        if(duration<TimeSpan.FromMilliseconds(1) || duration>TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(duration));
        if(amount<=0 || item==Guid.Empty) throw new ArgumentException("Choose an item and positive quantity.");
        var world=JobStopping;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        linked.Token.ThrowIfCancellationRequested();
        if(Session is not { LocalOnly:true,HasServerAuthority:true,LocalPlayerId:long player } ||
            Volatile.Read(ref InventoryReservation.Reserve) is not {} reserve) return null;
        if(!RecipeCatalog.Items.TryGetValue(item,out var spec) ||
            (!spec.Divisible && decimal.Truncate(amount)!=amount)) return null;
        var claim=new InventoryReservation(this,source,item,amount,duration,world);
        return await reserve(claim,player,linked.Token).ConfigureAwait(false) ? claim : null;
    }

    /// <summary>Recheck a physical route through linked conveyor systems on the simulation thread.</summary>
    public Task<RouteResult> RouteNetworkAsync(InventoryKey source,InventoryKey destination,Guid item,
        decimal amount,bool preview=true,CancellationToken token=default) =>
        RouteCoreAsync(source,[destination],item,amount,preview,token,null,null,true);
}
