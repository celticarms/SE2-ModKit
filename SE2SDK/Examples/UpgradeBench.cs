using SE2ML;

public sealed class Entry : SE2Mod
{
    protected override void OnLoad()
    {
        Api.StorageReady+=_=>Api.After(TimeSpan.FromSeconds(5),async ct=>{
            foreach(var slot in Enum.GetValues<UpgradeSlot>())
                if(Api.LoadUpgrade(slot.ToString())!=null)
                    Api.Log($"Restore {slot}: {await Api.RestoreUpgradeAsync(slot.ToString(),ct)}");
        });
        Api.RegisterCommand(Api.Id,"Inspect, install or remove one production upgrade",async (args,ct)=>{
            const string usage="UpgradeBench list | show id | install|save|remove id slot | mount id slot partId | restore|forget slot";
            if(args.Length==1 && args[0]=="list")
                return string.Join(", ",Api.GetBlocks().Where(b=>Api.GetMachineRecipes(b.Id)!=null)
                    .Take(30).Select(b=>$"{b.Id} {b.GridName} {b.Properties?.Name}"));
            if(args.Length==2 && args[0] is "restore" or "forget" &&
               Enum.TryParse<UpgradeSlot>(args[1],true,out var profile) && Enum.IsDefined(profile))
                return (args[0]=="forget"?Api.ForgetUpgrade(profile.ToString()):
                    await Api.RestoreUpgradeAsync(profile.ToString(),ct))?"OK":"No matching profile or eligible mount.";
            if(args.Length<2 || !long.TryParse(args[1],out var id) || Api.GetMachineRecipes(id)==null)
                return usage;
            if((args.Length==3 || args.Length==4 && args[0]=="mount") && Enum.TryParse<UpgradeSlot>(args[2],true,out var slot) && Enum.IsDefined(slot))
            {
                bool accepted;
                if(args[0]=="save"){
                    Api.SaveUpgrade(slot.ToString(),id,slot);
                    return $"Saved {slot} for this world.";
                }
                if(args[0] is "install" or "mount")
                {
                    decimal factor=slot switch { UpgradeSlot.Speed=>1.5m,UpgradeSlot.Yield=>2m,_=>0.75m };
                    if(args[0]=="mount"){
                        if(args.Length!=4 || !long.TryParse(args[3],out var part))return usage;
                        accepted=await Api.MountUpgradeAsync(id,part,new(slot,factor),ct);
                    }
                    else accepted=await Api.InstallUpgradeAsync(id,new(slot,factor),ct);
                }
                else if(args[0]=="remove")accepted=await Api.RemoveUpgradeAsync(id,slot,ct);
                else return usage;
                if(!accepted) return "Refused. Check access, active power sink and slot owner.";
            }
            else if(args.Length!=2 || args[0]!="show") return usage;
            var state=await Api.ReadProductionAsync(id);
            var modules=string.Join(", ",Api.GetProductionUpgrades(id).Select(s=>$"{s.Module.Slot} x{s.Module.Factor} ({s.Owner} mount={s.MountId})"));
            var power=Api.GetResourceInputs(id).FirstOrDefault(i=>i.Resource=="Electricity");
            return $"{id} speed {state.Speed} yield {state.Yield} flow {power?.Current} MW [{modules}]";
        });
    }
}
