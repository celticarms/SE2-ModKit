using SE2ML;
using System.Globalization;

public sealed class Entry : SE2Mod
{
    private long watched;

    protected override void OnLoad()
    {
        Api.WorldUnloaded+=_=>Interlocked.Exchange(ref watched,0);
        Api.RecipeChanged+=change=>{
            if(change.BlockId==Interlocked.Read(ref watched))Api.Log($"Recipe {change}");
        };
        Api.ProductionCompleted+=change=>{
            if(change.BlockId==Interlocked.Read(ref watched))Api.Log($"Production {change}");
        };
        Api.ResourcesChanged+=change=>{
            if(change.After.BlockId==Interlocked.Read(ref watched))
                Api.Log($"Inputs {string.Join(", ",change.After.Inputs)} outputs {string.Join(", ",change.After.Outputs)}");
        };
        Api.RegisterCommand(Api.Id,"Check a conveyor path, pull items or log one machine",async (args,ct)=>{
            if(args.Length==2 && args[0]=="watch" && long.TryParse(args[1],out var id))
            {
                if(id!=0 && Api.GetBlock(id)==null)return "Unknown block.";
                Interlocked.Exchange(ref watched,id);
                return id==0?"Stopped.":$"Watching {id} in SE2ML.log";
            }
            if(args.Length==6 && args[0]=="check" && long.TryParse(args[1],out var source) &&
               int.TryParse(args[2],out var from) && long.TryParse(args[3],out var destination) &&
               int.TryParse(args[4],out var to) && Guid.TryParse(args[5],out var item))
            {
                var data=await Api.DiagnoseConveyorAsync(new(source,from),new(destination,to),item,ct);
                return $"{data.Status} nodes={data.Path?.Hops.Length} accepts={data.Accepts} pull={data.CanPull} push={data.CanPush}";
            }
            if(args.Length==5 && args[0]=="pull" && long.TryParse(args[1],out var block) &&
               int.TryParse(args[2],out var slot) && Guid.TryParse(args[3],out var type) &&
               decimal.TryParse(args[4],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount))
                return (await Api.RequestItemsAsync(new(new(block,slot),type,amount,TimeSpan.FromSeconds(8)),ct)).ToString();
            return "RequestDesk watch id|0 / check source slot dest slot itemGuid / pull dest slot itemGuid amount";
        });
    }
}
