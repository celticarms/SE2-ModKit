using SE2ML;

public sealed class Entry : SE2Mod
{
    protected override void OnLoad()=>Install(Api,Api.Id);

    private const string Key="supply-v1";
    private readonly object gate=new();
    private IDisposable? worker;
    private ProductionReport? latest;
    private volatile bool paused;
    private bool ready;

    private void Start(ModContext api,SavedSchedule saved)
    {
        worker?.Dispose();
        paused=saved.Paused;
        Volatile.Write(ref latest,null);
        worker=api.ResumeSchedule(Key,TimeSpan.FromSeconds(1),report=>Volatile.Write(ref latest,report));
    }

    internal void Install(ModContext api,string command)
    {
        void Pause(bool value)
        {
            lock(gate)
            {
                if(!ready || worker==null) return;
                api.PauseSchedule(Key,value);
                paused=value;
            }
        }
        api.WorldLoaded+=world=>api.AddProductionDashboard(()=>Volatile.Read(ref latest),()=>paused,Pause);
        api.StorageReady+=world=>{
            lock(gate)
            {
                ready=true;
                if(api.LoadSchedule(Key) is {} saved) Start(api,saved);
            }
        };
        api.WorldUnloaded+=world=>{
            lock(gate)
            {
                ready=false;
                worker?.Dispose();
                worker=null;
                Volatile.Write(ref latest,null);
            }
        };
        api.RegisterCommand(command,"Saved cross-grid heavy plate production",async (args,ct)=>{
            var world=api.WorldStopping;
            lock(gate)
            {
                if(!ready) return "Waiting for world storage.";
                if(args.Length==1 && args[0]=="stop")
                {
                    worker?.Dispose();
                    worker=null;
                    api.RemoveSchedule(Key);
                    Volatile.Write(ref latest,null);
                    return "Removed order. Existing queues remain.";
                }
                if(args.Length==1 && args[0] is "pause" or "resume" && worker!=null)
                {
                    Pause(args[0]=="pause");
                    return paused?"Paused":"Running";
                }
            }
            if(args.Length!=7 || args[0] is not ("preview" or "start") ||
               !long.TryParse(args[1],out var connector) || !long.TryParse(args[2],out var source) ||
               !long.TryParse(args[3],out var smelter) || !long.TryParse(args[4],out var home) ||
               !long.TryParse(args[5],out var assembler) || !int.TryParse(args[6],out var target) || target<1)
                return $"{command} preview|start outboundConnector supplyCargo smelter homeCargo assembler target OR pause|resume|stop";
            if(api.GetConnectorPair(connector) is not {} pair) return "Connect the supplier to the factory first.";
            ProductionStage Bind(long id,string prefix)
            {
                var machine=api.GetMachineRecipes(id) ?? throw new ArgumentException($"No machine at {id}");
                var recipe=machine.Recipes.Select(r=>api.RecipeCatalog.Recipes[r]).Single(r=>r.Subtype.StartsWith(prefix,StringComparison.Ordinal));
                return new(id,recipe.Id,recipe.Outputs.Single().Item,4);
            }
            var plate=Bind(assembler,"Heavy-dutyPlateAssembler");
            var steel=Bind(smelter,"ItemRecipeSmelterSteelPlate");
            ProductionSchedule plan=new(pair.RemoteGrid,new(home,0),new(home,0),[plate],
                [new("Heavy plate",plate.Product,target,80)],1)
                { Supplier=new(pair,new(source,0),[steel.Product],[steel],1) };
            var preview=await api.RunScheduleAsync(plan,true,ct);
            var status=preview.Orders[0].Status;
            if(args[0]=="preview" || status is "TopologyChanged" or "Unavailable" or "DockChanged") return status;
            lock(gate)
            {
                world.ThrowIfCancellationRequested();
                api.SaveSchedule(Key,plan);
                Start(api,api.LoadSchedule(Key)!);
            }
            return "Saved and started. "+status;
        });
    }
}
