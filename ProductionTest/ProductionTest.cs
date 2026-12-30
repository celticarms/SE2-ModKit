using SE2ML;

public sealed class ProductionTest : IMod
{
    public void OnLoad(ModContext context)
    {
        context.WorldLoaded += world => _ = Inspect();
        async Task Inspect()
        {
            try
            {
                var blocks = context.GetBlocks().Where(b => b.HasProduction).ToArray();
                context.Log($"Found {blocks.Length} converters");
                foreach (var b in blocks.Take(15)) context.Log($"{b.Id} {b.Properties?.Name} grid {b.GridId}");
                await Task.Delay(18000).ConfigureAwait(false);
                var pair = blocks.Where(b => b.GridId == 1 && b.Properties?.Name == "Refinery").Take(2).ToArray();
                if (pair.Length == 2)
                {
                    var id = pair[0].Id;
                    var before = await context.ReadProductionAsync(id);
                    var control = await context.ReadProductionAsync(pair[1].Id);
                    if (!before.Crafting && before.RequestedPower == 0 && before.CurrentFlow == 0)
                    {
                        context.Log($"Baseline {id} {before}");
                        try
                        {
                            await context.SetProductionAsync(id,1.25f,1.10m);
                            await context.SetPowerRequestAsync(id,10m);
                            await Task.Delay(1200).ConfigureAwait(false);
                            context.Log($"Live {id} {await context.ReadProductionAsync(id)}");
                            context.Log($"Control {pair[1].Id} unchanged={control == await context.ReadProductionAsync(pair[1].Id)}");
                        }
                        finally
                        {
                            try
                            {
                                var now = await context.ReadProductionAsync(id);
                                if (now.RequestedPower == 10m) await context.SetPowerRequestAsync(id,0);
                            }
                            finally { await context.SetProductionAsync(id,before.Speed,before.Yield); }
                        }
                        await Task.Delay(1200).ConfigureAwait(false);
                        context.Log($"Final {id} {await context.ReadProductionAsync(id)}");
                    }
                }
                foreach (var group in blocks.GroupBy(b => b.DefinitionId).Take(5))
                {
                    var target = group.First();
                    var other = group.Skip(1).FirstOrDefault();
                    var baseline = other == null ? null : await context.ReadProductionAsync(other.Id);
                    var result = await context.TestProductionAsync(target.Id);
                    context.Log($"{target.Properties?.Name} {target.Id}: {result}");
                    if (other != null)
                        context.Log($"Peer {other.Id} unchanged={baseline == await context.ReadProductionAsync(other.Id)}");
                }
            }
            catch (Exception ex) { context.Log($"Failure: {ex}"); }
        }
    }
}
