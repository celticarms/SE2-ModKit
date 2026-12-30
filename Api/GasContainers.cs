namespace SE2ML;

/// <summary>One native resource container. Capacity uses StorageUnit, e.g. Liters or KilowattHours.</summary>
public sealed record ResourceContainerInfo(Guid ResourceId,string Resource,string StorageUnit,decimal Capacity)
{
    public bool IsGasBottle => Resource is "Oxygen" or "Hydrogen" && StorageUnit=="Liters" && Capacity>0;
}

internal readonly record struct ContainerEdit(InventoryKey Key,InventoryItemSnapshot Stack,decimal Ratio)
{
    internal bool Allows(InventorySnapshot data,RecipeItemInfo item)
    {
        // The SE2 metadata setter addresses a definition, never an individual slot.
        if(Ratio is <0 or >1 || Stack.ContainerFillRatio is not (>=0 and <=1) || Stack.Amount!=1 ||
            item.Container is not { Capacity:>0 } || item.Id!=Stack.Definition || data.Key!=Key ||
            Stack.StackNumber==0 || Stack.StackNumber>data.Items.Length) return false;
        var current=data.Items[(int)Stack.StackNumber-1];
        return current.Definition==Stack.Definition && current.StackNumber==Stack.StackNumber &&
            current.Amount==Stack.Amount && current.ContainerFillRatio==Stack.ContainerFillRatio &&
            data.Items.Count(s=>s.Definition==item.Id)==1;
    }
}

public static partial class InventoryAccess
{
    internal static Func<ContainerEdit,long,CancellationToken,Task<bool>>? SetGas;
}

public sealed partial class ModContext
{
    /// <summary>Create one resource container with a specific fill fraction. Refuses ambiguous merges.</summary>
    public Task<decimal> AddContainerAsync(InventoryKey inventory,Guid definition,decimal ratio,
        CancellationToken cancellationToken=default) =>
        EditInventoryAsync(new(inventory,definition,1,true,InitialFill:ratio),cancellationToken);

    /// <summary>Set an individual resource container's fill fraction on an authorized local host.
    /// Fails if the sample changed or multiple instances of this item could be affected.</summary>
    public async Task<bool> SetContainerFillAsync(InventoryKey inventory,InventoryItemSnapshot stack,
        decimal ratio,CancellationToken cancellationToken=default)
    {
        using var source=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancellationToken);
        source.Token.ThrowIfCancellationRequested();
        var edit=new ContainerEdit(inventory,stack,ratio);
        long owner=inventory.BlockId;
        if(Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer } session ||
            viewer==0 || owner==0 || inventory.Index<0 ||
            (owner<0 ? session.Character is not { IsAlive:true } body || body.IdentityId!=viewer || body.EntityId!=owner
                     : !OwnershipAccess.CanEdit(owner)) ||
            !session.RecipeCatalog.Items.TryGetValue(stack.Definition,out var item) ||
            GetInventory(inventory) is not { } data || !edit.Allows(data,item) ||
            Volatile.Read(ref InventoryAccess.SetGas) is not { } request) return false;
        return await request(edit,viewer,source.Token).ConfigureAwait(false);
    }
}
