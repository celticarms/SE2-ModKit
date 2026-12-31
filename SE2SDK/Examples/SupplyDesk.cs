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
    private ProductionControls? panel;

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
        api.WorldLoaded+=world=>panel=api.CreateProductionControls(()=>Volatile.Read(ref latest),()=>paused,Pause);
        api.WorldUnloaded+=world=>Interlocked.Exchange(ref panel,null)?.Dispose();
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
                if(args.Length==1 && args[0] is "controls" or "dwell" && latest!=null && panel!=null)
                {
                    if(panel.IsOpen){panel.Close();return "Cursor released.";}
                    panel.DwellEnabled=args[0]=="dwell";
                    return panel.TryOpen()?"Return to the HUD. Escape releases the pointer.":"Cursor already in use.";
                }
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
            if(args.Length==1 && args[0]=="status")
            {
                var report=Volatile.Read(ref latest);
                return report==null ? "No production report." :
                    (paused?"Paused ":"")+string.Join(", ",report.Orders.Select(o=>$"{o.Name} {o.Stored}/{o.Target} {o.Status}"));
            }
            if(args.Length==2 && args[0]=="peer" && long.TryParse(args[1],out var port))
            {
                var link=api.GetConnection(port);
                if(link?.Kind!=ConnectionKind.Connector) return "Connector unavailable.";
                return link.Attached ? $"Connected to {link.OtherBlockId}" :
                    link.ReadyBlockId is long id ? $"Ready for {id}" : "No peer in range.";
            }
            if(args.Length==2 && args[0]=="docks" && long.TryParse(args[1],out var grid))
                return string.Join(", ",api.GetInboundDocks(grid).Select(p=>$"grid {p.LocalGrid}: {p.LocalBlock} -> {p.RemoteBlock}"));
            if(args.Length==3 && args[0] is "dock" or "undock" &&
                long.TryParse(args[1],out var connector) && long.TryParse(args[2],out var peer))
                return await api.RequestDockAsync(connector,peer,args[0]=="dock",ct) ?
                    "Request issued. Verify with docks." : "Connector refused or peer changed.";
            bool auto=args.Length>=6 && args[0] is "check" or "network" or "paths";
            int offset=auto?1:4;
            if((auto ? args.Length>20 || args.Length%2!=0 : args.Length!=7 || args[0] is not ("preview" or "start")) ||
                args.Skip(1).Any(a=>!long.TryParse(a,out _)) ||
                !int.TryParse(args[offset+2],out int target) || target<1)
                return $"{command} network|check|paths homeCargo assembler target supplyCargo smelter [more pairs] OR docks gridId OR peer connector OR dock|undock connector peer OR status|controls|dwell|pause|resume|stop";
            long home=long.Parse(args[offset]),assembler=long.Parse(args[offset+1]);
            var factory=api.GetBlock(home)?.GridId ?? throw new ArgumentException("Factory cargo unavailable.");
            ProductionStage Bind(long id,string prefix)
            {
                var machine=api.GetMachineRecipes(id) ?? throw new ArgumentException($"No machine at {id}");
                var recipe=machine.Recipes.Select(r=>api.RecipeCatalog.Recipes[r]).Single(r=>r.Subtype.StartsWith(prefix,StringComparison.Ordinal));
                return new(id,recipe.Id,recipe.Outputs.Single().Item,4);
            }
            var plate=Bind(assembler,"Heavy-dutyPlateAssembler");
            var sources=new List<ProductionSupplier>();
            var docks=api.GetInboundDocks(factory);
            for(int i=auto?4:2;i<(auto?args.Length:4);i+=2)
            {
                long source=long.Parse(args[i]),smelter=long.Parse(args[i+1]);
                var upstream=api.GetBlock(source)?.GridId;
                var pair=docks.FirstOrDefault(d=>d.LocalGrid==upstream && (auto || d.LocalBlock==long.Parse(args[1])));
                if(pair==null || api.GetBlock(smelter)?.GridId!=upstream) return $"No docked supplier for cargo {source}.";
                var steel=Bind(smelter,"ItemRecipeSmelterSteelPlate");
                sources.Add(new(pair,new(source,0),[steel.Product],[steel],1){AutoDetect=auto});
            }
            ProductionSchedule plan=new(factory,new(home,0),new(home,0),[plate],
                [new("Heavy plate",plate.Product,target,80)],1)
                { Suppliers=System.Collections.Immutable.ImmutableArray.CreateRange(sources),RequirePhysicalPath=true };
            if(args[0]=="paths")
            {
                var checks=await api.ValidateProductionPathsAsync(plan,ct);
                return string.Join(", ",checks.Select(p=>$"{p.BlockId} {p.Leg} {p.Path?.Hops.Length.ToString()??"NO PATH"}"));
            }
            var preview=await api.RunScheduleAsync(plan,true,ct);
            var status=preview.Orders[0].Status;
            if(args[0] is "preview" or "check" || status is "TopologyChanged" or "Unavailable" or "DockChanged" or "NoInputPath" or "NoOutputPath" or "NoDockPath") return status;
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
