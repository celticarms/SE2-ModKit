using SE2ML;

public sealed class Entry : SE2Mod
{
    protected override void OnLoad()=>Install(Api,Api.Id);

    private IDisposable? worker;
    private const string Profile="fleet-v1";
    private readonly object gate=new();

    private void Start(ModContext api)
    {
        lock(gate)
        {
            worker?.Dispose();
            worker=api.ResumeProduction(Profile,TimeSpan.FromSeconds(2),r=>
            {
                if(r.Status!="Satisfied") api.Log($"{r.Status} stored {r.Stored} pending {r.Pending} " +
                    string.Join(", ",r.Machines.Select(m=>$"{m.MachineId} {m.Step.Status}")));
            });
        }
    }

    internal void Install(ModContext api,string command)
    {
        api.StorageReady+=_=>{
            if(api.LoadProductionProfile(Profile)!=null) Start(api);
        };
        api.WorldUnloaded+=_=>{ lock(gate){ worker?.Dispose(); worker=null; } };
        api.RegisterCommand(command,"Preview, enable or stop a saved fleet",async (args,token)=>
        {
            if(args.Length==1 && args[0]=="stop")
            {
                lock(gate)
                {
                    worker?.Dispose();
                    worker=null;
                    api.RemoveProductionProfile(Profile);
                }
                return "Stopped and removed the fleet profile. Existing machine queues are unchanged.";
            }
            if(args.Length<7 || args[0] is not ("preview" or "enable") ||
               !long.TryParse(args[1],out var supply) || !long.TryParse(args[2],out var store) ||
               !Guid.TryParse(args[3],out var recipe) || !Guid.TryParse(args[4],out var product) ||
               !int.TryParse(args[5],out var quantity) || quantity<1 || args.Skip(6).Any(a=>!long.TryParse(a,out _)) ||
               api.GetBlock(supply) is not {} cargo)
                return $"{command} preview|enable supplyId destinationId recipeGuid productGuid quantity machineId ... OR {command} stop";
            var machines=args.Skip(6).Select(long.Parse).ToArray();
            var rule=new StockRule(cargo.GridId,new(supply,0),new(store,0),new(recipe,product,quantity,4));
            var world=api.WorldStopping;
            var report=await api.BalanceStockAsync(rule,machines,true,token);
            world.ThrowIfCancellationRequested();
            if(args[0]=="preview" || report.Status is "Unavailable" or "TopologyChanged")
                return $"{report.Status} stored {report.Stored}, pending {report.Pending}. "+
                    string.Join(", ",report.Machines.Select(m=>$"{m.MachineId} {m.Step.Status} {m.Step.Batches}"));
            lock(gate)
            {
                world.ThrowIfCancellationRequested();
                api.SaveProductionProfile(Profile,rule,machines);
                Start(api);
            }
            return $"Automation enabled for this save. Use {command} stop to disable.";
        });
    }
}
