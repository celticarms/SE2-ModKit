using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Combine filters on the current world. Omitted filters match everything.</summary>
public sealed record BlockQuery
{
    /// <summary>Exact device category, independent of translated display names.</summary>
    public DeviceKind? Kind { get; init; }
    /// <summary>Positive SE2ML grid identifier.</summary>
    public long? GridId { get; init; }
    /// <summary>Exact grid name, ignoring case.</summary>
    public string? GridName { get; init; }
    /// <summary>Match the block's name or component fallback, ignoring case.</summary>
    public string? Name { get; init; }
    /// <summary>Match an exact definition GUID, including unpowered blocks.</summary>
    public Guid? DefinitionId { get; init; }
    /// <summary>Whether the block has an inventory.</summary>
    public bool? HasInventory { get; init; }
    /// <summary>Require a sampled working state. Missing readings never match either value.</summary>
    public bool? Working { get; init; }
}

public sealed partial class ModContext
{
    /// <summary>Filter indexed blocks without making per-block requests to the game thread.</summary>
    public ImmutableArray<Block> FindBlocks(BlockQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var token=JobStopping;
        if(token.IsCancellationRequested) return [];
        var matches=ImmutableArray.CreateBuilder<Block>();
        foreach(var b in GetBlocks())
        {
            if(query.GridId is long id && b.GridId!=id ||
                query.DefinitionId is Guid definition && b.DefinitionId!=definition ||
                query.HasInventory is bool inventory && b.HasInventory!=inventory ||
                query.GridName!=null && !string.Equals(b.GridName,query.GridName,StringComparison.OrdinalIgnoreCase) ||
                query.Name!=null && !string.Equals(b.Properties?.Name ?? b.ComponentType,query.Name,StringComparison.OrdinalIgnoreCase))
                continue;
            if(query.Kind!=null || query.Working!=null)
            {
                var device=GetDevice(b.Id);
                if(device==null || query.Kind!=null && query.Kind!=device.Kind ||
                    query.Working!=null && query.Working!=device.Working) continue;
            }
            matches.Add(new(this,b));
        }
        return token.IsCancellationRequested ? [] : matches.ToImmutable();
    }
}

public sealed partial class Block
{
    /// <summary>Latest device state or null if absent or no longer in this world.</summary>
    public DeviceInfo? Device => Exists ? context.GetDevice(Id) : null;
    /// <summary>Read existing inventory samples without scheduling a full scan.</summary>
    public ImmutableArray<InventorySnapshot> Inventories => Exists ? context.GetInventories(Id) : [];
}
