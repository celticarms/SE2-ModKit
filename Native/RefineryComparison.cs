using System.Diagnostics;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Library.Mathematics;
using Converter = Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters.ItemConverterComponent;
using Data = Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters.ItemConverterComponent.StaticItemConverterData;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private static ItemRecipeDefinition Magnet(Converter machine)
    {
        foreach (var category in machine.Definition.RecipeDefinitions)
        foreach (var list in category.Value)
        foreach (var recipe in list.Recipes)
            if (recipe.Guid == Guid.Parse("393539f1-8646-4b0b-b181-68a5b63cff7d")) return recipe;
        throw new InvalidOperationException("Missing permanent magnet recipe");
    }

    private async Task CompareRefineries()
    {
        static void Log(string text) => LoaderRuntime.Log("[RefineryAB] " + text);
        var scene = Session.Scene;
        const long a = 4788, b = 4787;
        const int runs = 6;
        try
        {
            await Task.Delay(22000).ConfigureAwait(false);
            if (closed) return;
            await scene.MoveToDCS();
            if (closed || !scene.IsCurrentThreadDCS()) return;
            var pair = new[]{a,b};
            var recipe = Magnet(machines[a]);
            var input = recipe.Inputs.Single();
            var output = recipe.Outputs.Single();
            var amount = input.Amount * (FixedPoint)runs;
            foreach (var id in pair)
            {
                var machine = machines[id];
                var power = powered[id];
                var d = machine.Entity.Data;
                var settings = d.Get<Data>();
                var queued = d.Get<Converter.ConversionQueueData>().ConversionQueue.Count;
                var current = d.TryGet<Converter.ConversionQueueItem>(out _);
                Log($"{id} grid={power.Grid.DisplayName} working={power.Working} queued={queued} current={current} input={machine.InputInventory.CountItem(input.Item)} output={machine.OutputInventory.CountItem(output.Item)}");
                if (Bridge.Find(id)?.Properties?.Name != "Refinery" || power.Grid.DisplayName.ToString() != "Green Station" ||
                    !power.Working || queued != 0 || current || machine.Crafting ||
                    machine.InputInventory.HasItem(input.Item) || machine.OutputInventory.HasItem(output.Item) ||
                    settings.SpeedMultiplier != 1 || (decimal)settings.EfficiencyMultiplier != 1 ||
                    Magnet(machine).Guid != recipe.Guid || (decimal)input.Amount != 10 || (decimal)output.Amount != 1)
                    throw new InvalidOperationException("Preflight failed");
            }

            var original = machines[b].Entity.Data.Get<Data>();
            var modified = original;
            modified.SpeedMultiplier = 1.5f;
            modified.EfficiencyMultiplier = 2;
            var changedPower = false;
            var watch = Stopwatch.StartNew();
            var previous = new decimal[]{-1,-1};
            var previousFlow = new decimal[]{-1,-1};
            try
            {
                if (!machines[b].Entity.Data.TryWrite(modified)) throw new Exception("Multiplier write failed");
                foreach (var id in pair)
                {
                    var inv = machines[id].InputInventory;
                    inv.AddItemByDef(input.Item,null,amount,false);
                    if (inv.CountItem(input.Item) != amount) throw new Exception("Input did not fit");
                }
                foreach (var id in pair)
                    if (!machines[id].TryEnqueueRecipe(recipe,runs)) throw new Exception("Queue rejected");
                watch.Restart();
                Log($"Queued {runs} x {recipe.Guid} each, input={amount}, base seconds={recipe.TimeToConvert.TotalSeconds}");
                while (watch.Elapsed.TotalSeconds < 18)
                {
                    await Task.Delay(35).ConfigureAwait(false);
                    if (closed) return;
                    await scene.MoveToDCS();
                    if (closed || !scene.IsCurrentThreadDCS()) return;
                    for(int i=0;i<2;i++)
                    {
                        var id = pair[i];
                        var machine = machines[id];
                        var sink = (DEntityContext)Sink!.GetValue(powered[id])!;
                        var node = sink.Get<ResourceNode>();
                        var flow = sink.TryGet<ResourceFlow>(out var f) ? (decimal)f.CurrentFlow : 0m;
                        var produced = (decimal)machine.OutputInventory.CountItem(output.Item);
                        if (previous[i] != produced || previousFlow[i] != flow)
                        {
                            Log($"{watch.Elapsed.TotalSeconds:F3}s id={id} crafting={machine.Crafting} ore={machine.InputInventory.CountItem(input.Item)} magnets={produced} request={node.MaxResourcesIn} flow={flow}");
                            previous[i] = produced;
                            previousFlow[i] = flow;
                        }
                        if (id == b && machine.Crafting && (decimal)node.MaxResourcesIn == 3200m)
                        {
                            node.MaxResourcesIn = 2400;
                            sink.Set(node);
                            changedPower = true;
                            Log("Applied active request 2400");
                        }
                    }
                    if (previous[0] >= runs && previous[1] >= runs*2 && previousFlow.All(v => v == 0)) break;
                }
            }
            finally
            {
                if (!closed && scene.IsCurrentThreadDCS())
                {
                    machines[b].Entity.Data.Set(original);
                    if (changedPower && Sink!.GetValue(powered[b]) is DEntityContext sink && sink.TryGet<ResourceNode>(out var node) && (decimal)node.MaxResourcesIn == 2400m)
                    {
                        node.MaxResourcesIn = machines[b].Crafting ? 3200 : 0;
                        sink.Set(node);
                    }
                    Log($"Restored settings. Results A={previous[0]} B={previous[1]}");
                }
            }
        }
        catch(Exception ex) { Log(ex.ToString()); }
    }
}
