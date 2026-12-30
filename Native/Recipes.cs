using System.Collections.Immutable;
using System.Collections.Frozen;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Utils;
using Keen.VRage.Library.Units;
using ConverterData=Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters.ItemConverterComponent;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private static string SubtypeOf(Definition definition) => string.IsNullOrWhiteSpace(definition.DebugNameShort)
        ? definition.Guid.ToString("N") : definition.DebugNameShort;

    private static string LabelOf(LocKey key,string fallback)
    {
        try
        {
            string? text=key.EvaluateText();
            if(!string.IsNullOrWhiteSpace(text)) return text;
        }
        catch(Exception) { /* Localization can be absent on a server. */ }
        return fallback;
    }

    private RecipeCatalog ReadRecipes()
    {
        var items=new Dictionary<Guid,RecipeItemInfo>();
        var recipes=new Dictionary<Guid,RecipeDefinitionInfo>();
        var construction=new Dictionary<Guid,ConstructionInfo>();
        var groups=new Dictionary<Guid,(ItemConverterRecipeCategoryDefinition Definition,HashSet<Guid> Ids)>();
        int failures=0;
        void Failure(Exception ex)
        {
            if(++failures<=3) LoaderRuntime.Log($"Recipe catalog skipped an unavailable definition: {ex.Message}");
        }

        var containers=ReadContainerDefinitions(Failure);
        void AddItem(ItemDefinition item)
        {
            if(items.ContainsKey(item.Guid)) return;
            string key=SubtypeOf(item);
            items.Add(item.Guid,new RecipeItemInfo(item.Guid,key,LabelOf(item.DisplayName,key),item.Type.ToString(),
                (decimal)item.MassPerUnit,item.IsStackable,item.IsDivisible,item.DisplayName.TextId.String)
                {
                    Container=containers.GetValueOrDefault(item.Guid),
                    DescriptionKey=item.Description.TextId.String,
                    Description=LabelOf(item.Description,"")
                });
        }
        RecipeIngredient Ingredient(ItemAmount pair)
        {
            AddItem(pair.Item);
            return new(pair.Item.Guid,(decimal)pair.Amount);
        }
        void AddRecipe(ItemRecipeDefinition recipe)
        {
            if(recipes.ContainsKey(recipe.Guid)) return;
            string key=SubtypeOf(recipe);
            var inputs=recipe.Inputs.Select(Ingredient).ToImmutableArray();
            var outputs=recipe.Outputs.Select(Ingredient).ToImmutableArray();
            recipes.Add(recipe.Guid,new(recipe.Guid,key,LabelOf(recipe.DisplayName,key),recipe.TimeToConvert,inputs,outputs)
            {
                LocalizationKey=recipe.DisplayName.TextId.String,
                Description=LabelOf(recipe.Description,""),
                DescriptionKey=recipe.Description.TextId.String
            });
        }

        void Read<T>(Action<T> add) where T:Definition
        {
            try
            {
                var manager=Singleton<DefinitionManager>.Instance;
                foreach(var d in manager.GetDefinitionsOfTypeAndDescendants<T>())
                    try { add(d); } catch(Exception ex) { Failure(ex); }
            }
            catch(Exception ex) { Failure(ex); }
        }
        Read<ItemDefinition>(AddItem);
        Read<ItemRecipeDefinition>(AddRecipe);
        var converters=new Dictionary<Guid,ImmutableArray<RecipeCategoryInfo>>();
        var production=new Dictionary<Guid,ProductionDefinitionInfo>();
        var ambiguous=new HashSet<Guid>();
        var inventoryDefinitions=new Dictionary<Guid,InventoryDefinitionInfo>();
        var inventoryBlocks=new Dictionary<Guid,ImmutableArray<InventoryDefinitionInfo>>();
        var ambiguousInventories=new HashSet<Guid>();
        void ReadInventories(Guid block,IEnumerable<InventoryDefinition> definitions)
        {
            if(ambiguousInventories.Contains(block)) return;
            var result=ImmutableArray.CreateBuilder<InventoryDefinitionInfo>();
            foreach(var def in definitions)
            {
                if(!inventoryDefinitions.TryGetValue(def.Guid,out var spec))
                    inventoryDefinitions.Add(def.Guid,spec=inventoryReader.Describe(def));
                result.Add(spec);
            }
            if(result.Count==0) return;
            if(inventoryBlocks.TryGetValue(block,out var prior) && !prior.SequenceEqual(result))
            {
                ambiguousInventories.Add(block);
                inventoryBlocks.Remove(block);
                return;
            }
            inventoryBlocks[block]=result.ToImmutable();
        }
        RecipeCategoryInfo Describe(ItemConverterRecipeCategoryDefinition category,IEnumerable<Guid> members)
        {
            string key=SubtypeOf(category);
            return new(category.Guid,key,LabelOf(category.DisplayName,key),members.Order().ToImmutableArray());
        }
        void ReadConverter(ItemConverterDefinition converter)
        {
            if(converters.ContainsKey(converter.Guid)) return;
            var categories=ImmutableArray.CreateBuilder<RecipeCategoryInfo>();
            foreach(var group in converter.RecipeDefinitions)
            {
                var category=group.Key;
                if(!groups.TryGetValue(category.Guid,out var existing))
                    groups[category.Guid]=existing=(category,[]);
                var ids=new HashSet<Guid>();
                foreach(var list in group.Value)
                foreach(var recipe in list.Recipes)
                {
                    try { AddRecipe(recipe); existing.Ids.Add(recipe.Guid); ids.Add(recipe.Guid); }
                    catch(Exception ex) { Failure(ex); }
                }
                categories.Add(Describe(category,ids));
            }
            converters.Add(converter.Guid,categories.ToImmutable());
        }
        Read<ItemConverterDefinition>(ReadConverter);
        // A composition connects a block to its converter even when no instance is placed.
        // Exclude ambiguous definitions. Individual live machines still expose their own exact lists.
        Read<EntityCompositeDefinition>(composite=>
        {
            if(composite.Definitions.IsDefaultOrEmpty) return;
            CubeBlockDefinition? block=null;
            ItemConverterDefinition? machine=null;
            bool multiple=false;
            foreach(var part in composite.Definitions)
            {
                if(part is CubeBlockDefinition cube)
                {
                    if(block!=null && cube.Guid!=block.Guid) return;
                    block=cube;
                }
                if(part is ItemConverterDefinition converter)
                {
                    if(machine!=null && machine.Guid!=converter.Guid) multiple=true;
                    machine=converter;
                }
            }
            if(block==null) return;
            try { ReadInventories(block.Guid,composite.Definitions.OfType<InventoryDefinition>()); }
            catch(Exception ex) { Failure(ex); }
            if(machine==null || ambiguous.Contains(block.Guid)) return;
            if(multiple || (production.TryGetValue(block.Guid,out var prior) && prior.ConverterDefinition!=machine.Guid))
            {
                ambiguous.Add(block.Guid);
                production.Remove(block.Guid);
                return;
            }
            ReadConverter(machine);
            float? idle=block is PowerableBlockDefinition { ConsumedResource: { } input } &&
                input.Type?.FlowRateUnits==Unit.Kilowatts ? (float)input.Amount/1000f : null;
            production[block.Guid]=new(block.Guid,machine.Guid,machine.SpeedMultiplier,
                (decimal)machine.EfficiencyMultiplier,converters[machine.Guid])
            {
                Kind=ProductionKind(block),
                StandbyMW=idle,
                OperationalMW=idle+(float)machine.ConsumedResource/1000f
            };
        });
        Read<CubeBlockDefinition>(block=>
        {
            if(block.Recipe is not { } recipe) return;
            construction[block.Guid]=new(block.Guid,recipe.BuildTimePerItem,
                recipe.CriticalItems.Select(Ingredient).ToImmutableArray(),
                recipe.OptionalItems?.Select(Ingredient).ToImmutableArray() ?? []);
        });
        var categories=groups.Values.Select(pair=>Describe(pair.Definition,pair.Ids));
        var gases=new Dictionary<Guid,string>();
        Read<ResourceTypeDefinition>(resource=>
        {
            if(ResourceName(resource) is "Oxygen" or "Hydrogen") gases[resource.Guid]=ResourceName(resource);
        });
        var result=new RecipeCatalog(items.Values,recipes.Values,categories,construction.Values,production.Values,inventoryBlocks)
            { GasResources=gases.ToFrozenDictionary() };
        LoaderRuntime.Log($"Production catalog: {items.Count} items, {recipes.Count} recipes, {groups.Count} categories, {production.Count} production blocks, {construction.Count} construction lists, {failures} errors.");
        return result;
    }

    // Use block kind localization IDs. A translated display name or a subtype containing
    // "Assembler" is insufficient to establish that another converter behaves as one.
    private static DeviceKind ProductionKind(CubeBlockDefinition block) => block.BlockKind?.Name.TextId.String switch
    {
        "Assembler"=>DeviceKind.Assembler,
        "Refinery"=>DeviceKind.Refinery,
        _=>DeviceKind.Production
    };

    // Called from the existing DCS device poll. The native queue excludes the active batch.
    private bool ObserveProduction(long id,ItemConverterComponent converter)
    {
        if(!RecipeAccess.Machines.TryGetValue(id,out var info)) return converter.Crafting;
        try
        {
            var data=converter.Entity.Data;
            if(data.TryGet<ConverterData.StaticItemConverterData>(out var settings) &&
                data.TryGet<ConverterData.ConversionQueueData>(out var pending))
            {
                var active=data.TryGet<ConverterData.ConversionQueueItem>(out var first);
                var queue=pending.ConversionQueue;
                var entries=ImmutableArray.CreateBuilder<MachineQueueEntry>(queue.Count+(active ? 1 : 0));
                float? progress=active ? null : 0;
                if(active)
                {
                    var recipe=first.Recipe.Value;
                    entries.Add(new(recipe.Guid,first.Times));
                    if(settings.SpeedMultiplier>0 && recipe.TimeToConvert>TimeSpan.Zero &&
                        data.TryGet<ConverterData.CurrentRecipeData>(out var current))
                        progress=(float)Math.Clamp(1-current.TimeLeft.TotalSeconds*settings.SpeedMultiplier/
                            recipe.TimeToConvert.TotalSeconds,0,1);
                }
                for(int i=0;i<queue.Count;i++)
                {
                    var item=queue[i];
                    entries.Add(new(item.Recipe.Value.Guid,item.Times));
                }
                var speed=settings.SpeedMultiplier;
                var efficiency=(decimal)settings.EfficiencyMultiplier;
                if(info.State is not { } prior || prior.Speed!=speed || prior.Efficiency!=efficiency ||
                    prior.Progress!=progress || !prior.Queue.SequenceEqual(entries))
                    RecipeAccess.Machines[id]=info with { State=new(speed,efficiency,progress,entries.MoveToImmutable()) };
                return converter.Crafting;
            }
        }
        catch(Exception ex) { Report(ex); }
        if(info.State!=null) RecipeAccess.Machines[id]=info with { State=null };
        return converter.Crafting;
    }

    private void TrackProduction(long id,ItemConverterComponent converter)
    {
        try
        {
            var definition=converter.Definition;
            var categoryIds=new HashSet<Guid>();
            var recipeIds=new HashSet<Guid>();
            foreach(var group in definition.RecipeDefinitions)
            {
                categoryIds.Add(group.Key.Guid);
                foreach(var list in group.Value)
                foreach(var recipe in list.Recipes) recipeIds.Add(recipe.Guid);
            }
            RecipeAccess.Machines[id]=new(converter.InputInventory?.InventoryIndex,converter.OutputInventory?.InventoryIndex,
                definition.SpeedMultiplier,(decimal)definition.EfficiencyMultiplier,
                categoryIds.Order().ToImmutableArray(),recipeIds.Order().ToImmutableArray());
            ObserveProduction(id,converter);
        }
        catch(Exception ex) { Report(ex); }
    }
}
