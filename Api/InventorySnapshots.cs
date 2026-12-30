using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Stack numbers are one-based positions within this sample. Re-read after a content change.</summary>
public sealed record InventoryItemSnapshot(uint StackNumber,Guid Definition,string Subtype,string Name,
    string Category,decimal Amount,decimal MassPerUnit)
{
    /// <summary>Fraction of resource capacity. Null when this stack has no usable resource metadata.</summary>
    public decimal? ContainerFillRatio { get; init; }
}

/// <summary>Read-only native inventory. SE2 uses kg and stack counts. Compatibility volumes are
/// capacity equivalents for legacy scripts at 1 L/kg, never measurements of physical space.</summary>
public sealed record InventorySnapshot(InventoryKey Key,decimal Mass,decimal MassLimit,int? StackLimit,
    decimal? FillRatio,ImmutableArray<InventoryItemSnapshot> Items,ImmutableArray<InventoryKey> Connected)
{
    public const decimal CubicMetresPerKilogram=0.001m;
    public decimal CompatibilityVolume => Mass*CubicMetresPerKilogram;
    public decimal CompatibilityMaxVolume => MassLimit*CubicMetresPerKilogram;
    /// <summary>IDs passing SE2's item filter at sample time. Null if unavailable. Empty rejects all items.</summary>
    public FrozenSet<Guid>? AcceptedDefinitions { get; init; }
    public bool Accepts(Guid definition) => AcceptedDefinitions?.Contains(definition)==true;

    /// <summary>Preview only. Live transfers also require permission, topology and fresh inventory state.</summary>
    public bool CanItemsBeAdded(RecipeItemInfo item,decimal amount)
    {
        if(amount<=0 || !Accepts(item.Id) || (!item.Divisible && decimal.Truncate(amount)!=amount) ||
            item.MassPerUnit<0 || Mass>MassLimit ||
            (item.MassPerUnit>0 && amount>(MassLimit-Mass)/item.MassPerUnit)) return false;
        if(StackLimit is not int max) return true;
        if(item.Stackable && Items.Any(s=>s.Definition==item.Id)) return true;
        return max-Items.Length >= (item.Stackable ? 1 : decimal.Ceiling(amount));
    }

    public decimal GetAmount(Guid definition)
    {
        decimal amount=0;
        foreach(var item in Items) if(item.Definition==definition) amount+=item.Amount;
        return amount;
    }
    public bool IsConnectedTo(InventoryKey destination) => destination==Key || Connected.Contains(destination);
}

public static partial class InventoryAccess
{
    private static readonly ConcurrentDictionary<long,ImmutableArray<InventorySnapshot>> samples=new();

    internal static void Publish(long owner,ImmutableArray<InventorySnapshot> inventories)
    {
        if(inventories.IsDefaultOrEmpty) Forget(owner);
        else samples[owner]=inventories;
    }
    internal static void Forget(long owner) => samples.TryRemove(owner,out _);
    internal static void ClearSnapshots() => samples.Clear();

    internal static ImmutableArray<InventorySnapshot> For(long id) =>
        samples.TryGetValue(id,out var found) ? found : [];
}

public sealed partial class ModContext
{
    /// <summary>Latest inventories in ascending native index order. Empty when unavailable or outside a world.</summary>
    public ImmutableArray<InventorySnapshot> GetInventories(long entityId)
    {
        // Client and server snapshots are published independently. A retired body cannot
        // expose its backpack while the client is switching to the next character.
        if(WorldStopping.IsCancellationRequested || (entityId<0 && Character?.EntityId!=entityId)) return [];
        return InventoryAccess.For(entityId);
    }

    public InventorySnapshot? GetInventory(InventoryKey key)
    {
        foreach(var snapshot in GetInventories(key.BlockId))
            if(snapshot.Key==key) return snapshot;
        return null;
    }
}
