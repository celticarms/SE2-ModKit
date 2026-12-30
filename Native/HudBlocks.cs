using System.Collections.Immutable;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Library.Memory;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private bool hudWarning;

    // Called by the existing 100 ms simulation scene refresh. The camera request crosses
    // scenes by ID and cell only. Validate both before reading a reused or replaced cell.
    private void SampleHudBlock()
    {
        var target=HudBlockAccess.Requested;
        if(target==null || Environment.TickCount64-target.Time>500)
        {
            HudBlockAccess.Latest=null;
            return;
        }
        try
        {
            if(!entityGrids.TryGetValue(target.Grid,out var entry)) return;
            var cell=target.Cell;
            var block=entry.Grid.CubeBlockStorage.TryGetCubeBlock(new(cell.X,cell.Y,cell.Z));
            if(block==null || block.IsDestroyed || !ids.TryGetValue(block,out long id) || id!=target.Block) return;

            var mounted=ImmutableArray.CreateBuilder<RecipeIngredient>();
            var prepaid=ImmutableArray.CreateBuilder<RecipeIngredient>();
            var items=new Buffer<ItemAmount>(Allocator.Pool,"SE2ML.Hud");
            try
            {
                // Use the native construction curve, including the first component convention.
                block.Definition.GetItemsForProgress(items.GetReference(),0,block.BuildProgress,false,block.EphemeralFirstItem);
                foreach(var item in items.ReadOnlyData)
                    mounted.Add(new(item.Item.Guid,(decimal)item.Amount));
                foreach(var item in block.Definition.Items.DistinctBy(i=>i.Item.Guid))
                {
                    decimal count=(decimal)block.CountPrepaidItem(item.Item);
                    if(count>0) prepaid.Add(new(item.Item.Guid,count));
                }
            }
            finally { items.Dispose(); }
            HudBlockAccess.Latest=new(id,block.BuildProgress,block.HealthIntegrity,block.EffectiveIntegrity,
                mounted.ToImmutable(),prepaid.ToImmutable());
        }
        catch(Exception ex)
        {
            HudBlockAccess.Latest=null;
            if(!hudWarning) LoaderRuntime.Log($"HUD construction sample unavailable: {ex.Message}");
            hudWarning=true;
        }
    }
}
