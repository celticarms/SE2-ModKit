using System.Collections.Immutable;
using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;

namespace SE2ML.Native;

internal sealed class InventoryReader
{
    // Each observer owns a world-local catalog. Mutable whitelist edits are compared by value.
    private ItemDefinition[]? catalog;
    private readonly ConditionalWeakTable<InventoryComponent,FilterSample> samples=new();
    private readonly Dictionary<(InventoryDefinition,ItemTypes),FrozenSet<Guid>> common=new();
    private bool warned;
    private sealed class FilterSample
    {
        internal InventoryDefinition? Definition;
        internal ItemTypes Types;
        internal HashSet<ItemDefinition>? Whitelist;
        internal FrozenSet<Guid>? Accepted;
    }
    private ItemDefinition[] Catalog => catalog??=Singleton<DefinitionManager>.Instance
        .GetDefinitionsOfTypeAndDescendants<ItemDefinition>().ToArray();

    internal ItemDefinition? Resolve(Guid id) => Catalog.FirstOrDefault(item=>item.Guid==id);

    internal InventoryDefinitionInfo Describe(InventoryDefinition definition)
    {
        var defaults=new InventoryObjectBuilder();
        var accepted=Catalog.Where(i=>i.CanFitInventoryFilter(definition,defaults)).Select(i=>i.Guid).ToFrozenSet();
        return new(definition.Guid,(decimal)definition.MaxMass,definition.MaxStacks,accepted);
    }

    private FrozenSet<Guid>? Accepted(InventoryComponent inventory)
    {
        try
        {
            var filter=inventory.DynamicFilter;
            var items=filter.WhitelistedItems;
            var key=(inventory.Definition,filter.WhitelistedTypes);
            if(items==null && common.TryGetValue(key,out var shared)) return shared;
            var sample=samples.GetOrCreateValue(inventory);
            if(items!=null && sample.Definition==inventory.Definition && sample.Types==filter.WhitelistedTypes &&
                sample.Whitelist?.SetEquals(items)==true) return sample.Accepted;
            var accepted=Catalog.Where(i=>i.CanFitInventoryFilter(inventory)).Select(i=>i.Guid).ToFrozenSet();
            if(items==null) return common[key]=accepted;
            sample.Definition=inventory.Definition;
            sample.Types=filter.WhitelistedTypes;
            sample.Whitelist=new(items);
            return sample.Accepted=accepted;
        }
        catch(Exception ex)
        {
            if(!warned) LoaderRuntime.Log($"Inventory acceptance unavailable: {ex.Message}");
            warned=true;
            return null;
        }
    }

    internal static decimal? ContainerFillRatio(IItemMetaData? metadata)
    {
        if(metadata is not ResourceContainerItemMetaData container) return null;
        decimal ratio=(decimal)container.FillRatio;
        return ratio is >=0 and <=1 ? ratio : null;
    }

    // Copy while on the owning scene. ItemStack has no persistent instance ID.
    internal InventorySnapshot Capture(InventoryComponent inv,long ownerId,InventorySnapshot? previous=null)
    {
        var key=new InventoryKey(ownerId,inv.InventoryIndex);
        var mass=inv.Mass;
        var stacks=inv.Items;
        var limit=inv.Definition.MaxStacks;
        var accepted=Accepted(inv);
        if(previous!=null && previous.Key==key && previous.Mass==(decimal)mass.Current &&
            previous.MassLimit==(decimal)mass.Max && previous.StackLimit==limit && previous.Items.Length==stacks.Length)
        {
            int i=0;
            for(;i<stacks.Length;i++)
            {
                var old=previous.Items[i];
                var stack=stacks[i];
                if(old.Definition!=stack.Definition.Guid || old.Amount!=(decimal)stack.Amount ||
                    old.MassPerUnit!=(decimal)stack.Definition.MassPerUnit ||
                    old.ContainerFillRatio!=ContainerFillRatio(stack.MetaData)) break;
            }
            if(i==stacks.Length) return previous.AcceptedDefinitions==accepted ? previous :
                previous with { AcceptedDefinitions=accepted };
        }
        var items=ImmutableArray.CreateBuilder<InventoryItemSnapshot>(stacks.Length);
        foreach(var stack in stacks)
        {
            var item=stack.Definition;
            items.Add(new((uint)items.Count+1,item.Guid,item.DebugNameShort ?? item.Guid.ToString("N"),
                item.DisplayName.ToString(),item.Type.ToString(),(decimal)stack.Amount,(decimal)item.MassPerUnit)
                { ContainerFillRatio=ContainerFillRatio(stack.MetaData) });
        }
        return new(key,(decimal)mass.Current,(decimal)mass.Max,limit,
            (decimal)mass.Max>0 ? (decimal)inv.GetFillRatio() : null,items.MoveToImmutable(),previous?.Connected ?? [])
            { AcceptedDefinitions=accepted };
    }
}

public sealed partial class BlockObserver
{
    private readonly InventoryReader inventoryReader=new();
    private readonly Dictionary<long,InventoryComponent[]> containers=new();
    private readonly Dictionary<InventoryComponent,InventoryKey> inventoryKeys=new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<InventoryKey> relatedScratch=[];
    private bool inventoriesPrimed;

    private void TrackInventories(CubeBlockComponent block,long id)
    {
        try
        {
            var parts=block.Entity.Components.OfType<InventoryComponent>().OrderBy(i=>i.InventoryIndex).ToArray();
            if(parts.Length==0) return;
            containers.Add(id,parts);
            foreach(var inv in parts) inventoryKeys[inv]=new(id,inv.InventoryIndex);
            if(inventoriesPrimed) CaptureInventories(id,true,true);
        }
        catch(Exception ex) { Report(ex); }
    }

    // Run after every initial endpoint has a key and before any WorldLoaded handler.
    private void PrimeInventories()
    {
        inventoriesPrimed=true;
        foreach(var id in containers.Keys) CaptureInventories(id,true,true);
    }

    private void ForgetInventories(long id)
    {
        if(containers.Remove(id,out var parts))
            foreach(var part in parts) inventoryKeys.Remove(part);
        InventoryAccess.Forget(id);
    }

    private void CloseInventories()
    {
        containers.Clear();
        inventoryKeys.Clear();
        relatedScratch.Clear();
        inventoriesPrimed=false;
        InventoryAccess.ClearSnapshots();
    }

    // DCS only. Each endpoint has its own outgoing links. Do not infer the reverse direction.
    private ImmutableArray<InventoryKey> Related(InventoryComponent inv,ImmutableArray<InventoryKey> previous)
    {
        try
        {
            // Stable native order needs only a prefix comparison, with no per-inventory hash table.
            int matched=0;
            bool collecting=false;
            foreach(var neighbor in inv.GetAllRelatedInventories())
            {
                if(ReferenceEquals(neighbor,inv) || !inventoryKeys.TryGetValue(neighbor,out var key)) continue;
                if(!collecting)
                {
                    if(matched<previous.Length && previous[matched]==key)
                    {
                        matched++;
                        continue;
                    }
                    collecting=true;
                    relatedScratch.Clear();
                    for(int i=0;i<matched;i++) relatedScratch.Add(previous[i]);
                }
                relatedScratch.Add(key);
            }
            if(!collecting) return matched==previous.Length ? previous : previous.Slice(0,matched);
            if(relatedScratch.Count==previous.Length)
            {
                int i=0;
                while(i<previous.Length && relatedScratch.Contains(previous[i])) i++;
                if(i==previous.Length) return previous; // reorder or duplicate
            }
            return relatedScratch.ToImmutableArray();
        }
        catch(Exception ex) { Report(ex); return []; }
    }

    // ItemsChangedSignal arrives once per entity, potentially covering several slots.
    private void CaptureInventoryContents(long id) => CaptureInventories(id,true,false);

    private void CaptureInventories(long id,bool contents,bool topology)
    {
        if(closed || !containers.TryGetValue(id,out var parts)) return;
        try
        {
            var previous=InventoryAccess.For(id);
            ImmutableArray<InventorySnapshot>.Builder? snapshots=null;
            for(int i=0;i<parts.Length;i++)
            {
                var inv=parts[i];
                var old=i<previous.Length && previous[i].Key.Index==inv.InventoryIndex ? previous[i] : null;
                var current=contents || old==null ? inventoryReader.Capture(inv,id,old) : old;
                if(topology)
                {
                    var related=Related(inv,current.Connected);
                    if(related!=current.Connected) current=current with { Connected=related };
                }
                if(snapshots==null)
                {
                    if(ReferenceEquals(current,old)) continue;
                    snapshots=ImmutableArray.CreateBuilder<InventorySnapshot>(parts.Length);
                    snapshots.AddRange(previous,i);
                }
                snapshots.Add(current);
            }
            if(snapshots!=null) InventoryAccess.Publish(id,snapshots.MoveToImmutable());
        }
        catch(Exception ex) { InventoryAccess.Forget(id); Report(ex); }
    }

    private async Task RefreshInventories()
    {
        var scene=Session.Scene;
        int pass=0;
        try
        {
            while(!closed && !Session.IsUnloading)
            {
                await Task.Delay(1000).ConfigureAwait(false);
                if(closed) return;
                await scene.MoveToDCS();
                if(closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading) return;
                // Signals are primary. Stagger verification across five polls for missed changes.
                pass=(pass+1)%5;
                foreach(var id in containers.Keys) CaptureInventories(id,id%5==pass,true);
            }
        }
        catch(Exception ex) { if(!closed) Report(ex); }
    }
}
