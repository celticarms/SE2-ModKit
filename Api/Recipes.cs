using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;

namespace SE2ML;

/// <summary>The native item category and unit mass in kilograms. SE2 inventories are mass-limited.</summary>
public sealed record RecipeItemInfo(Guid Id,string Subtype,string DisplayName,string Category,
    decimal MassPerUnit,bool Stackable,bool Divisible,string? LocalizationKey=null)
{
    public ResourceContainerInfo? Container { get; init; }
    public string? Description { get; init; }
    public string? DescriptionKey { get; init; }

    /// <summary>Equivalent cubic metres per unit at 1 L/kg for legacy scripts.</summary>
    public decimal CompatibilityVolume => MassPerUnit*InventorySnapshot.CubicMetresPerKilogram;
}

/// <summary>Static inventory limits from an unambiguous block composition. Live filters may differ.</summary>
public sealed record InventoryDefinitionInfo(Guid Id,decimal MassLimit,int? StackLimit,FrozenSet<Guid> AcceptedDefinitions)
{
    public decimal CompatibilityMaxVolume => MassLimit*InventorySnapshot.CubicMetresPerKilogram;
}

public readonly record struct RecipeIngredient(Guid Item,decimal Amount);
public sealed record RecipeDefinitionInfo(Guid Id,string Subtype,string DisplayName,TimeSpan Duration,
    ImmutableArray<RecipeIngredient> Inputs,ImmutableArray<RecipeIngredient> Outputs)
{
    public string? LocalizationKey { get; init; }
    public string? Description { get; init; }
    public string? DescriptionKey { get; init; }
}
public sealed record RecipeCategoryInfo(Guid Id,string Subtype,string DisplayName,ImmutableArray<Guid> Recipes);
public sealed record ConstructionInfo(Guid BlockDefinition,TimeSpan BuildTimePerItem,
    ImmutableArray<RecipeIngredient> Critical,ImmutableArray<RecipeIngredient> Optional);

/// <summary>Definition defaults and exact recipe membership for an unambiguous production block.</summary>
public sealed record ProductionDefinitionInfo(Guid BlockDefinition,Guid ConverterDefinition,float BaseSpeed,
    decimal BaseEfficiency,ImmutableArray<RecipeCategoryInfo> Categories)
{
    public DeviceKind Kind { get; init; }=DeviceKind.Production;
    /// <summary>Base electrical input and base plus the active converter's demand, excluding other components.</summary>
    public float? StandbyMW { get; init; }
    public float? OperationalMW { get; init; }
}

/// <summary>Remaining batches, including the active batch. Entries have no native persistent IDs.</summary>
public readonly record struct MachineQueueEntry(Guid Recipe,int Batches);
/// <summary>Latest simulation sample. The active recipe, if any, is first. Progress is per batch.</summary>
public sealed record MachineRecipeState(float Speed,decimal Efficiency,float? Progress,
    ImmutableArray<MachineQueueEntry> Queue);

/// <summary>Supported recipes and definition defaults for one placed machine, independent of queue state.</summary>
public sealed record MachineRecipes(int? InputIndex,int? OutputIndex,float BaseSpeed,decimal BaseEfficiency,
    ImmutableArray<Guid> Categories,ImmutableArray<Guid> Recipes)
{
    public MachineRecipeState? State { get; init; }
}

/// <summary>World definitions copied on the native simulation thread. Quantities and times are per batch.</summary>
public sealed class RecipeCatalog
{
    public static RecipeCatalog Empty { get; }=new([],[],[],[]);
    public FrozenDictionary<Guid,RecipeItemInfo> Items { get; }
    public FrozenDictionary<Guid,string> GasResources { get; internal init; }=FrozenDictionary<Guid,string>.Empty;
    public FrozenDictionary<Guid,RecipeDefinitionInfo> Recipes { get; }
    public FrozenDictionary<Guid,RecipeCategoryInfo> Categories { get; }
    public FrozenDictionary<Guid,ConstructionInfo> Construction { get; }
    public FrozenDictionary<Guid,ProductionDefinitionInfo> Production { get; }
    public FrozenDictionary<Guid,ImmutableArray<InventoryDefinitionInfo>> Inventories { get; }
    private readonly FrozenDictionary<Guid,ImmutableArray<RecipeDefinitionInfo>> byOutput;

    internal RecipeCatalog(IEnumerable<RecipeItemInfo> items,IEnumerable<RecipeDefinitionInfo> recipes,
        IEnumerable<RecipeCategoryInfo> categories,IEnumerable<ConstructionInfo> construction,
        IEnumerable<ProductionDefinitionInfo>? production=null,
        IReadOnlyDictionary<Guid,ImmutableArray<InventoryDefinitionInfo>>? inventories=null)
    {
        Items=items.ToFrozenDictionary(i=>i.Id);
        Recipes=recipes.ToFrozenDictionary(r=>r.Id);
        Categories=categories.ToFrozenDictionary(c=>c.Id);
        Construction=construction.ToFrozenDictionary(c=>c.BlockDefinition);
        Production=(production ?? []).ToFrozenDictionary(c=>c.BlockDefinition);
        Inventories=inventories?.ToFrozenDictionary() ?? FrozenDictionary<Guid,ImmutableArray<InventoryDefinitionInfo>>.Empty;
        byOutput=Recipes.Values.SelectMany(r=>r.Outputs.Select(o=>(o.Item,Recipe:r)))
            .GroupBy(o=>o.Item)
            .ToFrozenDictionary(g=>g.Key,g=>g.Select(o=>o.Recipe).DistinctBy(r=>r.Id).OrderBy(r=>r.Id).ToImmutableArray());
    }

    /// <summary>Returns all alternatives, including recipes producing this item as a by-product.</summary>
    public ImmutableArray<RecipeDefinitionInfo> Producing(Guid item) =>
        byOutput.TryGetValue(item,out var choices) ? choices : [];
}

public sealed partial record SessionInfo
{
    public RecipeCatalog RecipeCatalog { get; init; }=RecipeCatalog.Empty;
}

public sealed partial class ModContext
{
    public RecipeCatalog RecipeCatalog => Session?.RecipeCatalog ?? RecipeCatalog.Empty;

    public MachineRecipes? GetMachineRecipes(long blockId) => WorldStopping.IsCancellationRequested ? null :
        RecipeAccess.Machines.GetValueOrDefault(blockId);
}

internal static class RecipeAccess
{
    internal static readonly ConcurrentDictionary<long,MachineRecipes> Machines=new();
}
