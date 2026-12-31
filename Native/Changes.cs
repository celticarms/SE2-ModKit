using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.DCS.Components;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly Dictionary<long, Action> listeners = new();

    private void Unwatch(long id)
    {
        if (!listeners.Remove(id, out var remove)) return;
        try { remove(); }
        catch (Exception ex) { Report(ex); }
    }

    private void Watch(CubeBlockComponent block, long id)
    {
        var entity = block.Entity;
        if (block is PowerableBlockComponent power)
        {
            var current = new PowerState(power.Enabled, power.Working, power.Supplied);
            void Change(PowerState next)
            {
                if (closed || current == next) return;
                var delta = new PowerChange(id, current, next);
                current = next;
                ModManager.Dispatch(context => context.Publish(delta));
            }
            void Enabled(Entity _, in bool value) => Change(current with { Enabled = value });
            void Working(Entity _, in bool value) => Change(current with { Working = value });
            void Supplied(Entity _, in bool value) => Change(current with { Supplied = value });
            PowerableBlockComponent.EnabledProperty.Subscribe(entity, Enabled);
            FunctionalBlockComponent.WorkingProperty.Subscribe(entity, Working);
            PowerableBlockComponent.SuppliedProperty.Subscribe(entity, Supplied);
            listeners[id] = () =>
            {
                PowerableBlockComponent.EnabledProperty.Unsubscribe(entity, Enabled);
                FunctionalBlockComponent.WorkingProperty.Unsubscribe(entity, Working);
                PowerableBlockComponent.SuppliedProperty.Unsubscribe(entity, Supplied);
            };
        }
        if(machines.TryGetValue(id,out var converter))WatchRecipes(id,converter);
        WatchWeapon(block,id);
        try { WatchDamage(block,id); } catch(Exception ex) { Report(ex); }
        if (entity.Components.OfType<InventoryComponent>().FirstOrDefault() is not { } inventory) return;
        // The signal carries all inventory slots on the entity in a single tick.
        inventory.TrackItemChanges(ItemChangeKind.All);
        void Changed(Entity _, ItemChange[] changes)
        {
            if (closed) return;
            try
            {
                CaptureInventoryContents(id);
                var batch = changes.Select(c => new InventoryChange(new(id, c.InventoryIndex),
                    c.Definition.Guid, c.Definition.DisplayName.ToString(), (decimal)c.Delta)).ToArray();
                InventoryBatch? notice=grids.TryGetValue(block.Grid,out var key) && batch.Length>0
                    ? new(key.Id,id,[..batch]) : null;
                Guid? recipe = null;
                // An incomplete converter must never suppress a valid inventory event.
                try
                {
                    if (machines.TryGetValue(id, out var machine) &&
                        machine.InputInventory is { } input && machine.OutputInventory is { } output)
                    {
                        var candidates = machine.Definition.RecipeDefinitions.SelectMany(group => group.Value)
                            .SelectMany(list => list.Recipes).DistinctBy(r => r.Guid)
                            .Select(r => new RecipeSignature(r.Guid, r.Inputs.Select(i => i.Item.Guid).ToArray(),
                                r.Outputs.Select(i => i.Item.Guid).ToArray()));
                        recipe = RecipeSignature.Match(batch, input.InventoryIndex, output.InventoryIndex, candidates);
                    }
                }
                catch (Exception ex) { Report(ex); }
                ModManager.Dispatch(context =>
                {
                    if(notice!=null) context.Publish(notice);
                    foreach (var item in batch) context.Publish(item);
                    if (recipe.HasValue) context.Publish(new ProductionCompletion(id, recipe.Value));
                });
            }
            catch (Exception ex) { Report(ex); }
        }
        InventoryComponent.ItemsChangedSignal.Subscribe(entity, Changed);
        listeners[id] = listeners.GetValueOrDefault(id) + (Action)(() =>
            InventoryComponent.ItemsChangedSignal.Unsubscribe(entity, Changed));
    }
}
