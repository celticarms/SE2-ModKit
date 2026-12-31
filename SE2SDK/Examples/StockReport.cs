using SE2ML;

public sealed class Entry : SE2Mod
{
    protected override void OnLoad()
    {
        Api.RegisterCommand(Api.Id, "Read inventories by exact grid name", async (args, token) =>
        {
            if (args.Length == 0 || Api.World == null) return $"In a world, try {Api.Id} Green Station";
            var inventories = await Api.WaitForInventoriesAsync(string.Join(" ", args), TimeSpan.FromSeconds(8), token);
            if (inventories.Length == 0) return "No matching inventories streamed in.";
            if (inventories.Select(i => i.GridId).Distinct().Count() != 1) return "Several grids share that name.";
            return $"{inventories.Length} inventories, {inventories.Sum(i => i.Mass):0.##} kg";
        });
        Api.ProductionCompleted += change => Api.Trace($"Block {change.BlockId} completed {change.Recipe}");
    }
}
