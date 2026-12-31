using SE2ML;

public sealed class Entry : SE2Mod
{
    protected override void OnLoad()
    {
        Api.RegisterCommand(Api.Id,"Inspect, install or remove one production upgrade",async (args,ct)=>{
            const string usage="UpgradeBench list | show id | install id Speed|Yield|Power | remove id Speed|Yield|Power";
            if(args.Length==1 && args[0]=="list")
                return string.Join(", ",Api.GetBlocks().Where(b=>Api.GetMachineRecipes(b.Id)!=null)
                    .Take(30).Select(b=>$"{b.Id} {b.GridName} {b.Properties?.Name}"));
            if(args.Length<2 || !long.TryParse(args[1],out var id) || Api.GetMachineRecipes(id)==null)
                return usage;
            if(args.Length==3 && Enum.TryParse<UpgradeSlot>(args[2],true,out var slot) && Enum.IsDefined(slot))
            {
                bool accepted;
                if(args[0]=="install")
                {
                    decimal factor=slot switch { UpgradeSlot.Speed=>1.5m,UpgradeSlot.Yield=>2m,_=>0.75m };
                    accepted=await Api.InstallUpgradeAsync(id,new(slot,factor),ct);
                }
                else if(args[0]=="remove")accepted=await Api.RemoveUpgradeAsync(id,slot,ct);
                else return usage;
                if(!accepted) return "Refused. Check access, active power sink and slot owner.";
            }
            else if(args.Length!=2 || args[0]!="show") return usage;
            var state=await Api.ReadProductionAsync(id);
            var modules=string.Join(", ",Api.GetProductionUpgrades(id).Select(s=>$"{s.Module.Slot} x{s.Module.Factor} ({s.Owner})"));
            var power=Api.GetResourceInputs(id).FirstOrDefault(i=>i.Resource=="Electricity");
            return $"{id} speed {state.Speed} yield {state.Yield} flow {power?.Current} MW [{modules}]";
        });
    }
}
