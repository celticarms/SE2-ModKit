namespace SE2ML;

public sealed partial class Block
{
    private readonly ModContext context;
    internal Block(ModContext context, BlockInfo info) => (this.context, Info, world) = (context, info, context.JobStopping);
    public BlockInfo Info { get; }
    public long Id => Info.Id;
    internal ModContext Context => context;
    public string Name => Info.Properties?.Name ?? Info.ComponentType;
    private readonly CancellationToken world;
    public bool Exists => !world.IsCancellationRequested && context.GetBlock(Id) != null;
    public Task<BlockInspection?> InspectAsync() => context.InspectAsync(Id);
    public Task<PowerState> PowerAsync() => context.ReadPowerAsync(Id);
    public Task<PowerState> SetEnabledAsync(bool enabled) => context.SetEnabledAsync(Id, enabled);
    public Task<ProductionState> ProductionAsync() => context.ReadProductionAsync(Id);
    public Task<ProductionState> SetProductionAsync(float speed, decimal yield) =>
        context.SetProductionAsync(Id, speed, yield);
    public Task<CraftState> CraftingAsync() => context.ReadCraftingAsync(Id);
    public Task<CraftState> QueueAsync(Guid recipe, int batches = 1) => context.QueueIfIdleAsync(Id, recipe, batches);
    public async Task<InventoryInfo[]> InventoriesAsync() =>
        (await context.ReadInventoriesAsync().ConfigureAwait(false)).Where(i => i.Key.BlockId == Id).ToArray();
    public ModSettings Settings => context.SettingsFor(Info);
}

public sealed partial class ModContext
{
    public Block? Block(long id) => GetBlock(id) is { } b ? new(this, b) : null;

    public IEnumerable<Block> Blocks(string? name = null, string? grid = null)
    {
        foreach (var info in GetBlocks())
        {
            if (grid != null && !string.Equals(grid, info.GridName, StringComparison.OrdinalIgnoreCase)) continue;
            if (name != null && !string.Equals(name, info.Properties?.Name ?? info.ComponentType, StringComparison.OrdinalIgnoreCase)) continue;
            yield return new Block(this, info);
        }
    }
}
