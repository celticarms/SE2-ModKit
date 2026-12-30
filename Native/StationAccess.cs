using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lcd;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using static Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters.ItemConverterComponent;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly Dictionary<(long,int),(LcdPanelSurfaceState Original,LcdPanelSurfaceState Written)> screens = new();

    private async Task<PanelState> Panel(long id,int index,string? text,bool restore,string? ownerPrefix)
    {
        if (closed) throw new InvalidOperationException("Session closed");
        var scene = Session.Scene;
        await scene.MoveToDCS();
        if (closed || Session.IsUnloading || !scene.IsCurrentThreadDCS()) throw new InvalidOperationException("Server unavailable");
        var block = ids.First(p => p.Value == id).Key;
        if (block.IsDestroyed || index < 0) throw new InvalidOperationException("Missing display");
        var key = (id,index);
        if((text!=null || restore) && SurfaceAccess.Claimed(id,index))
            throw new InvalidOperationException("Display is in use by a mod.");
        foreach (var component in block.Entity.Components)
        {
            if (component is not LcdMultiPanelComponent lcd) continue;
            if (index >= lcd.SurfaceCount) { index -= lcd.SurfaceCount; continue; }
            var current = lcd.GetSurfaceState(index);
            var owned = screens.TryGetValue(key,out var saved);
            if (owned && !current.Equals(saved.Written))
                throw new InvalidOperationException("Panel edited externally, will not overwrite");
            if (restore && owned)
            {
                lcd.SetSurfaceState(index,saved.Original);
                if (!lcd.GetSurfaceState(index).Equals(saved.Original)) throw new InvalidOperationException("Panel restore failed");
                screens.Remove(key);
            }
            else if (text != null && !restore)
            {
                if (!owned && ((!string.IsNullOrWhiteSpace(current.Text) && (string.IsNullOrEmpty(ownerPrefix) || !current.Text.StartsWith(ownerPrefix,StringComparison.Ordinal))) || current.Images is { Length: > 0 }))
                    throw new InvalidOperationException("Panel already in use");
                var next = current;
                next.Text = text;
                next.Content = LcdPanelContent.TextAndImage;
                next.FontSize = 30f;
                screens[key] = (owned ? saved.Original : current,next);
                if (!next.Equals(current)) lcd.SetSurfaceState(index,next);
            }
            var result = lcd.GetSurfaceState(index);
            return new(lcd.GetSurfaceEffectiveDisplayName(index),result.Content.ToString(),result.Text,restore && owned);
        }
        throw new InvalidOperationException("No such LCD surface");
    }

    private Task<CraftState> Craft(long id,Guid? recipe,int batches,bool trial) => CraftCore(id,recipe,batches,trial,null,default);
    private async Task<CraftState> CraftCore(long id,Guid? recipe,int batches,bool trial,long? viewer,CancellationToken token)
    {
        if (closed) throw new InvalidOperationException("Session closed");
        var scene = Session.Scene;
        await scene.MoveToDCS();
        if (closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() || !machines.TryGetValue(id,out var machine))
            throw new InvalidOperationException("No converter");
        token.ThrowIfCancellationRequested();
        if(viewer is long player && !CanWrite(id,player)) return new([],0,false,false);
        var data = machine.Entity.Data;
        int Waiting() => data.Get<ConversionQueueData>().ConversionQueue.Count;
        var active = machine.Crafting || data.TryGet<ConversionQueueItem>(out _);
        var options = new Dictionary<Guid,ItemRecipeDefinition>();
        foreach (var group in machine.Definition.RecipeDefinitions)
        foreach (var list in group.Value)
        foreach (var r in list.Recipes)
            if (r.Outputs.Length == 1 && r.Outputs[0].Amount > 0) options[r.Guid] = r;
        var outputs = options.Values.Select(r => new RecipeOutput(r.Guid,r.Outputs[0].Item.Guid,
            r.Outputs[0].Item.DisplayName.ToString(),(decimal)r.Outputs[0].Amount)).ToArray();
        var accepted = false;
        if (recipe is Guid guid && !active && Waiting() == 0 && options.TryGetValue(guid,out var chosen))
        {
            try
            {
                accepted = machine.TryEnqueueRecipe(chosen,batches);
                if (accepted)
                {
                    var queue = data.Get<ConversionQueueData>().ConversionQueue;
                    if (queue.Count != 1 || queue[0].Recipe.Value != chosen || queue[0].Times != batches)
                        throw new InvalidOperationException("Queue verification failed");
                }
            }
            finally
            {
                if (trial && Waiting() == 1 && data.Get<ConversionQueueData>().ConversionQueue[0].Recipe.Value == chosen)
                    machine.DequeueRecipe(0);
                if (trial && Waiting() != 0) throw new InvalidOperationException("Queue restore failed");
            }
        }
        return new(outputs,Waiting(),active,accepted);
    }
}
