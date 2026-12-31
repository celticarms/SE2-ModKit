namespace SE2ML;

public readonly record struct InventoryKey(long BlockId, int Index);
public sealed record InventoryStack(Guid Definition, string Name, decimal Amount)
{
    public string Category { get; init; } = "";
}
public sealed record InventoryInfo(InventoryKey Key, long GridId, string GridName, string Block,
    InventoryStack[] Items, InventoryKey[] Connected)
{
    public decimal Mass { get; init; }
    public decimal MassLimit { get; init; }
}
public sealed record InventoryCounts(decimal Source, decimal Destination);
public sealed record InventoryTrial(InventoryCounts Before, InventoryCounts During, InventoryCounts After);

public static partial class InventoryAccess
{
    internal static Func<InventoryKey,InventoryKey,Guid,decimal,Task<decimal>>? Move;
    internal static Func<InventoryEdit,long,CancellationToken,Task<decimal>>? Edit;

    public static Task<decimal> TransferAsync(this ModContext context, InventoryKey source,
        InventoryKey destination, Guid definition, decimal amount) =>
        context.WhileActive(() => (Volatile.Read(ref Move) ?? throw new InvalidOperationException("No native session"))
            (source,destination,definition,amount));

    internal static Func<Task<InventoryInfo[]>>? Scan;
    internal static Func<long?,CancellationToken,Task<InventoryInfo[]>>? ScanGrid;
    internal static Func<InventoryKey,InventoryKey,Guid,Task<InventoryTrial?>>? Trial;
    public static Task<InventoryInfo[]> ReadInventoriesAsync(this ModContext context) =>
        (Volatile.Read(ref Scan) ?? throw new InvalidOperationException("No native session"))();

    /// <summary>Wait for a streamed grid to appear. Cancel with the world or return empty on timeout.</summary>
    public static async Task<InventoryInfo[]> WaitForInventoriesAsync(this ModContext context,string gridName,
        TimeSpan timeout,CancellationToken token=default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gridName);
        if(timeout<=TimeSpan.Zero || timeout>TimeSpan.FromMinutes(5))throw new ArgumentOutOfRangeException(nameof(timeout));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(context.WorldStopping,context.Stopping,token);
        using var until=CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
        until.CancelAfter(timeout);
        try{
            while(true){
                until.Token.ThrowIfCancellationRequested();
                var all=await context.ReadInventoriesAsync().WaitAsync(until.Token).ConfigureAwait(false);
                var matches=all.Where(x=>x.GridName.Trim().Equals(gridName.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
                if(matches.Length!=0)return matches;
                await Task.Delay(1500,until.Token).ConfigureAwait(false);
            }
        }catch(OperationCanceledException) when(!linked.IsCancellationRequested && until.IsCancellationRequested){return [];}
    }

    // Null means no eligible transfer. The server restores the quantity before returning.
    public static Task<InventoryTrial?> TestTransferAsync(this ModContext context,
        InventoryKey source, InventoryKey destination, Guid definition) =>
        context.WhileActive(() => (Volatile.Read(ref Trial) ?? throw new InvalidOperationException("No native session"))
            (source,destination,definition));
}

// The server checks the same rules against the live component immediately before writing.
internal readonly record struct InventoryEdit(InventoryKey Key,Guid Definition,decimal Amount,bool Add,
    InventoryItemSnapshot? Stack=null,decimal? InitialFill=null)
{
    internal bool Allows(InventorySnapshot sample,RecipeItemInfo item)
    {
        if(sample.Key!=Key || Definition==Guid.Empty || Definition!=item.Id || Amount<=0 ||
            (!item.Divisible && decimal.Truncate(Amount)!=Amount)) return false;
        if(InitialFill.HasValue && (!Add || Amount!=1 || InitialFill is <0 or >1 ||
            item.Container is not { Capacity:>0 } || (item.Stackable && sample.GetAmount(Definition)>0))) return false;
        if(Add) return Stack==null && sample.CanItemsBeAdded(item,Amount);
        if(Stack==null) return sample.GetAmount(Definition)>=Amount;
        if(Stack.Definition!=Definition || Stack.Amount<Amount || Stack.StackNumber==0 ||
            Stack.StackNumber>sample.Items.Length) return false;
        var current=sample.Items[(int)Stack.StackNumber-1];
        return current.StackNumber==Stack.StackNumber && current.Definition==Definition && current.Amount==Stack.Amount &&
            current.ContainerFillRatio==Stack.ContainerFillRatio;
    }
}

public sealed partial class ModContext
{
    /// <summary>Create items with their native default metadata in an authorized local inventory.
    /// Returns the amount actually added, or zero if refused. Use TransferAsync to move existing items.</summary>
    public Task<decimal> AddItemsAsync(InventoryKey inventory,Guid definition,decimal amount,
        CancellationToken cancellationToken=default) =>
        EditInventoryAsync(new(inventory,definition,amount,true),cancellationToken);

    /// <summary>Consume existing items without spawning debris. Returns the amount removed or zero.</summary>
    public Task<decimal> RemoveItemsAsync(InventoryKey inventory,Guid definition,decimal amount,
        CancellationToken cancellationToken=default) =>
        EditInventoryAsync(new(inventory,definition,amount,false),cancellationToken);

    /// <summary>Consume from one sampled stack only if its position, definition and amount still match.</summary>
    public Task<decimal> RemoveItemsAtAsync(InventoryKey inventory,InventoryItemSnapshot stack,decimal? amount=null,
        CancellationToken cancellationToken=default) =>
        EditInventoryAsync(new(inventory,stack.Definition,amount??stack.Amount,false,stack),cancellationToken);

    private async Task<decimal> EditInventoryAsync(InventoryEdit edit,CancellationToken cancellationToken)
    {
        using var source=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancellationToken);
        source.Token.ThrowIfCancellationRequested();
        long owner=edit.Key.BlockId;
        if(Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer } session ||
            viewer==0 || owner==0 || edit.Key.Index<0 ||
            (owner<0 ? session.Character is not { IsAlive:true } body || body.IdentityId!=viewer || body.EntityId!=owner
                     : !OwnershipAccess.CanEdit(owner)) ||
            !session.RecipeCatalog.Items.TryGetValue(edit.Definition,out var item) ||
            GetInventory(edit.Key) is not { } sample || !edit.Allows(sample,item) ||
            Volatile.Read(ref InventoryAccess.Edit) is not { } request) return 0;
        return await request(edit,viewer,source.Token).ConfigureAwait(false);
    }
}
