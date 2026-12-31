using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private async Task<T> WithInventories<T>(Func<Dictionary<InventoryKey,InventoryComponent>,T> action,long? gridId=null,CancellationToken token=default)
    {
        if (closed) throw new WorldClosingException();
        var scene = Session.Scene;
        await scene.MoveToDCS();
        if (closed || Session.IsUnloading) throw new WorldClosingException();
        if (!scene.IsCurrentThreadDCS())
            throw new InvalidOperationException("Server simulation unavailable");
        var map = new Dictionary<InventoryKey,InventoryComponent>();
        foreach (var (block,id) in ids)
        {
            token.ThrowIfCancellationRequested();
            if (block.IsDestroyed || (gridId.HasValue && (!grids.TryGetValue(block.Grid,out var grid) || grid.Id!=gridId))) continue;
            foreach (var component in block.Entity.Components)
                if (component is InventoryComponent inv) map.Add(new(id,inv.InventoryIndex),inv);
        }
        return action(map);
    }

    private Task<InventoryInfo[]> ScanInventories() => ScanGrid(null,default);

    private Task<InventoryInfo[]> ScanGrid(long? gridId,CancellationToken token) => WithInventories(map =>
    {
        var keys = map.ToDictionary(p => p.Value,p => p.Key);
        var selected = map.Keys.Select(k=>k.BlockId).ToHashSet();
        var owners = ids.Where(p=>selected.Contains(p.Value)).ToDictionary(p => p.Value,p => p.Key);
        return map.Select(pair =>
        {
            var (key,inv) = pair;
            var block = owners[key.BlockId];
            var info = Read(block);
            var stacks = inv.Items.ToArray().Select(s => new InventoryStack(s.Definition.Guid,
                s.Definition.DisplayName.ToString(),(decimal)s.Amount) { Category = s.Definition.Type.ToString() }).ToArray();
            var connected = inv.GetAllRelatedInventories().Where(i => i != inv && keys.ContainsKey(i))
                .Select(i => keys[i]).Distinct().ToArray();
            return new InventoryInfo(key,info.GridId,block.Grid.DisplayName.ToString(),
                info.Properties!.Name,stacks,connected) { Mass = (decimal)inv.Mass.Current, MassLimit = (decimal)inv.Mass.Max };
        }).ToArray();
    },gridId,token);

    private Task<decimal> Transfer(InventoryKey source, InventoryKey destination, Guid definition, decimal amount)
        => WithInventories(map =>
    {
        var session=ClientAccess.Current?.Session;
        if(session==null || !session.HasServerAuthority ||
            (!session.LocalOnly && (!OwnershipAccess.CanEdit(source.BlockId) || !OwnershipAccess.CanEdit(destination.BlockId)))) return 0m;
        if (source.BlockId == destination.BlockId || !map.TryGetValue(source,out var a) ||
            !map.TryGetValue(destination,out var b) || !a.GetAllRelatedInventories().Contains(b) ||
            !b.GetAllRelatedInventories().Contains(a)) return 0m;
        foreach (var stack in a.Items)
            if (stack.Definition.Guid == definition) return MoveChecked(a,b,stack.Definition,amount);
        return 0m;
    });

    private static decimal MoveChecked(InventoryComponent a, InventoryComponent b, ItemDefinition item, decimal amount)
    {
        if (amount <= 0 || amount > (decimal)a.CountItem(item) ||
            !item.CanFitInventoryFilter(b) || !a.CanPushTo(b,item) || !b.CanPullFrom(a,item)) return 0;
        var requested = (Keen.VRage.Library.Mathematics.FixedPoint)amount;
        if ((decimal)requested != amount) return 0;
        var from = a.CountItem(item);
        var to = b.CountItem(item);
        a.TransferByDef(b,item,null,requested,true);
        var moved = from - a.CountItem(item);
        if (moved < 0 || moved > requested || moved != b.CountItem(item) - to)
            throw new InvalidOperationException($"Unexpected transfer delta for {item.Guid}, stop routing");
        return (decimal)moved;
    }
    private Task<InventoryTrial?> TrialTransfer(InventoryKey source, InventoryKey destination, Guid definition)
        => TrialCore(source,destination,definition,null,default);
    private Task<InventoryTrial?> TrialCore(InventoryKey source,InventoryKey destination,Guid definition,RouteRequest? request,CancellationToken token)
        => WithInventories<InventoryTrial?>(map =>
    {
        if (ClientAccess.Current?.Session is not { LocalOnly:true,HasServerAuthority:true } ||
            source.BlockId == destination.BlockId || !map.TryGetValue(source,out var a) ||
            !map.TryGetValue(destination,out var b) || !a.GetAllRelatedInventories().Contains(b) ||
            !b.GetAllRelatedInventories().Contains(a)) return null;
        foreach (var stack in a.Items)
        {
            var item = stack.Definition;
            if (item.Guid != definition || stack.Amount < 1 || !item.CanFitInventoryFilter(a) ||
                !item.CanFitInventoryFilter(b) || !a.CanPushTo(b,item) || !b.CanPullFrom(a,item) ||
                !b.CanPushTo(a,item) || !a.CanPullFrom(b,item)) continue;
            InventoryCounts Counts() => new((decimal)a.CountItem(item),(decimal)b.CountItem(item));
            var before = Counts();
            InventoryCounts during;
            try
            {
                if(request==null) MoveChecked(a,b,item,1);
                else RouteCore(request,token,map);
                during = Counts();
            }
            finally
            {
                var delta = b.CountItem(item) - (Keen.VRage.Library.Mathematics.FixedPoint)before.Destination;
                if (delta > 0) b.TransferByDef(a,item,null,delta,false);
                if (Counts() != before) throw new InvalidOperationException($"Restore failed {source} {destination} {definition} {before} {Counts()}");
            }
            return during == before ? null : new(before,during,Counts());
        }
        return null;
    });
}
