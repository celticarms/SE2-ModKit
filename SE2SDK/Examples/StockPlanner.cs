using SE2ML;

// Read-only by default. Each explicit "apply" runs just one live step.
public sealed class Entry : SE2Mod
{
    protected override void OnLoad()
    {
        Api.LogisticsChanged+=change=>Api.Log($"Grid update {change}. Check bindings before the next step.");
        Api.RegisterCommand(Api.Id,"Preview a stock rule or apply one step",async (args,token)=>
        {
            if(args.Length!=7 || args[0] is not ("preview" or "apply") ||
                !long.TryParse(args[1],out var id) || Api.Block(id) is not {} machine ||
                !long.TryParse(args[2],out var source) || !long.TryParse(args[3],out var destination) ||
                !Guid.TryParse(args[4],out var recipe) || !Guid.TryParse(args[5],out var item) ||
                !int.TryParse(args[6],out var quantity) || quantity<=0)
                return $"{Api.Id} preview|apply machineId supplyId destinationId recipeGuid itemGuid quantity";
            var rule=new StockRule(machine.Info.GridId,new(source,0),new(destination,0),
                new StockTarget(recipe,item,quantity,2));
            var result=await machine.RunStockRuleAsync(rule,args[0]=="preview",token);
            return $"{result.Status}, stored before step {result.Stock}, batches {result.Batches}, moved {result.Transfer?.Moved??0}";
        });
    }
}
