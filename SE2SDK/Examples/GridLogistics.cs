using SE2ML;

public sealed class Entry : SE2Mod
{
    protected override void OnLoad() =>
        Api.RegisterCommand(Api.Id,"Show inventory, conveyors, queues and supply by grid ID",
            (args,token)=>Query(Api,args,token));

    internal static async Task<string> Query(ModContext api,string[] args,CancellationToken token)
    {
        if(args.Length==1 && long.TryParse(args[0],out var grid))
            return await Report(api,grid,token);
        if(args.Length==5 && long.TryParse(args[0],out grid) &&
            long.TryParse(args[1],out var a) && int.TryParse(args[2],out var ai) &&
            long.TryParse(args[3],out var b) && int.TryParse(args[4],out var bi))
        {
            var path=await api.FindConveyorPathAsync(grid,new(a,ai),new(b,bi),token);
            return path==null ? "No physical path on this grid." :
                string.Join(" -> ",path.Hops.Select(h=>$"block {h.BlockId} node {h.Node}"+(h.Filtered?" (filter)":"")));
        }
        return "Expected grid ID optionally followed by source block ID, slot, destination block ID and slot.";
    }

    internal static async Task<string> Report(ModContext api,long grid,CancellationToken token)
    {
        var scan=await api.ReadGridLogisticsAsync(grid,token);
        var lines=new List<string> { $"Grid {grid}: {scan.Bins.Count} inventories, {scan.Bins.Values.Sum(i=>i.Peers.Length)/2} reciprocal pairs" };
        foreach(var (item,count) in scan.Totals.OrderByDescending(p=>p.Value).Take(12))
            lines.Add($"{api.RecipeCatalog.Items.GetValueOrDefault(item)?.Subtype ?? item.ToString()} x{count}");
        foreach(var id in scan.Bins.Keys.Select(k=>k.BlockId).Distinct())
            if(api.GetMachineRecipes(id)!=null && api.Block(id) is {} block && await block.ReadQueueAsync(token) is {} queue)
                lines.Add($"Machine {id}: active {queue.Active?.Batches??0}, waiting {queue.Waiting.Sum(e=>(long)e.Batches)}");
        foreach(var r in api.GetGridResources(grid))
            lines.Add($"{r.Name}: {r.Supply.Consumed}/{r.Supply.Available}, requested {r.Supply.Requested}, underfed {r.UnderfedBlocks.Length}");
        return string.Join(Environment.NewLine,lines);
    }
}
