using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Items.ResourceContainers;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Library.Units;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private static Dictionary<Guid,ResourceContainerInfo> ReadContainerDefinitions(Action<Exception> failure)
    {
        var result=new Dictionary<Guid,ResourceContainerInfo>();
        try
        {
            var config=Singleton<DefinitionManager>.Instance.GetConfiguration<ResourceContainerItemsConfiguration>();
            foreach(var pair in config.Containers)
            {
                var spec=pair.Value;
                if(spec.Resource is not { } resource || spec.MaxStored<=0) continue;
                // Electrical storage uses kW seconds internally. Gas storage is already in liters.
                decimal capacity=(decimal)spec.MaxStored;
                if(resource.StorageUnits==Unit.KilowattHours && resource.FlowRateUnits==Unit.Kilowatts) capacity/=3600;
                result[pair.Key.Guid]=new(resource.Guid,ResourceName(resource),resource.StorageUnits.ToString(),capacity);
            }
        }
        catch(Exception ex) { failure(ex); }
        return result;
    }

    private async Task<bool> SetGasLevel(ContainerEdit edit,long viewer,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=viewer || !session.RecipeCatalog.Items.TryGetValue(edit.Stack.Definition,out var item) ||
            EditableInventory(edit.Key,viewer,session) is not { } inventory ||
            inventoryReader.Resolve(item.Id) is not { } definition ||
            !edit.Allows(inventoryReader.Capture(inventory,edit.Key.BlockId),item) ||
            inventory.TryGetItemMetadataByDefinition(definition) is not ResourceContainerItemMetaData metadata ||
            (decimal)metadata.FillRatio!=edit.Stack.ContainerFillRatio) return false;
        // Never mutate shared defaults or the live stack before SE2 receives the command.
        var copy=metadata.DeepClone();
        copy.FillRatio=(FixedPoint)edit.Ratio;
        token.ThrowIfCancellationRequested();
        inventory.SetItemMetadataByDefinition(definition,copy);
        if(edit.Key.BlockId>0) CaptureInventoryContents(edit.Key.BlockId);
        return inventory.TryGetItemMetadataByDefinition(definition) is ResourceContainerItemMetaData actual &&
            actual.FillRatio==copy.FillRatio;
    }
}
