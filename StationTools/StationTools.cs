using SE2ML;

public sealed class StationTools : IMod
{
    public void OnLoad(ModContext api)
    {
        int inventory = 0, power = 0, production = 0, ticks = 0;
        string Report() => $"Scans={ticks} inventory changes={inventory} power changes={power} completions={production}";
        api.InventoryChanged += e =>
        {
            if (Interlocked.Increment(ref inventory) <= 6) api.Log($"Inventory event {e}");
        };
        api.PowerChanged += e =>
        {
            if (Interlocked.Increment(ref power) <= 4 || e.BlockId == 579) api.Log($"Power event {e}");
        };
        api.ProductionCompleted += e =>
        {
            Interlocked.Increment(ref production);
            api.Log($"Production event {e}");
        };
        api.RegisterCommand("station", "Show activity in the current world", (_, _) => Task.FromResult(Report()));
        api.WorldLoaded += world =>
        {
            inventory = power = production = ticks = 0;
            var refineries = api.Blocks("Refinery", "Green Station").ToArray();
            api.Log($"Refineries={refineries.Length} storage={world.StorageId != null}");
            api.Every(TimeSpan.FromSeconds(10), async token =>
            {
                var all = await api.ReadInventoriesAsync().WaitAsync(token);
                Interlocked.Increment(ref ticks);
                foreach (var block in refineries.Where(b => b.Exists && api.World?.StorageId != null))
                {
                    var settings = block.Settings;
                    if (!settings.Read("watch", false)) continue;
                    var quantity = all.Where(i => i.Key.BlockId == block.Id).SelectMany(i => i.Items).Sum(i => i.Amount);
                    if (quantity < settings.Read("low", 10)) api.Log($"Low stock #{block.Id}: {quantity}");
                }
                if (ticks <= 3) api.Log($"Inventories={all.Length} {Report()}");
            });
        };
        api.StorageReady += world =>
        {
            api.After(TimeSpan.FromSeconds(3), _ =>
            {
                int visits = api.Settings.Read("activations", 0) + 1;
                api.Settings.Write("activations", visits);
                api.Log($"Activations={visits}");
                return Task.CompletedTask;
            });
        };
        api.Terminal.Button("Log block details", (b, _) =>
        {
            api.Log($"{b.Name} #{b.Id} on {b.Info.GridName}");
            return Task.CompletedTask;
        });
        api.Terminal.Toggle("Watch inventory", b => b.Settings.Read("watch", false), (b, value, _) =>
        {
            b.Settings.Write("watch", value);
            api.Log($"Watch #{b.Id} = {value}");
            return Task.CompletedTask;
        }, b => b.Name == "Refinery" && b.Info.GridName == "Green Station" && api.World?.StorageId != null);
        api.Terminal.Slider("Low stock threshold", 0, 100, b => b.Settings.Read("low", 10), (b, value, _) =>
        {
            b.Settings.Write("low", value);
            api.Log($"Threshold #{b.Id} = {value}");
            return Task.CompletedTask;
        }, b => b.Name == "Refinery" && b.Info.GridName == "Green Station" && api.World?.StorageId != null);
    }
}
