using SE2ML;

public sealed class Entry : SE2Mod
{
    protected override void OnLoad()=>Install(Api,Api.Id);

    private readonly object gate=new();
    private IDisposable? worker;
    private ProductionReport? current;
    private int generation;

    private void Stop()
    {
        lock(gate)
        {
            generation++;
            worker?.Dispose();
            worker=null;
            Volatile.Write(ref current,null);
        }
    }

    internal void Install(ModContext api,string command)
    {
        api.WorldLoaded+=world=>api.AddProductionDashboard(()=>Volatile.Read(ref current));
        api.WorldUnloaded+=_=>Stop();
        api.RegisterCommand(command,"Preview or run an ore-to-parts schedule",async (args,token)=>
        {
            if(args.Length==1 && args[0]=="stop")
            {
                Stop();
                return "Schedule stopped. Materials and existing queues remain.";
            }
            if(args.Length!=8 || args[0] is not ("preview" or "start") ||
                !long.TryParse(args[1],out var supply) || !long.TryParse(args[2],out var destination) ||
                !float.TryParse(args[3],System.Globalization.CultureInfo.InvariantCulture,out var reserve) ||
                args.Skip(4).Any(a=>!long.TryParse(a,out _)) || api.GetBlock(supply) is not {} cargo)
                return $"{command} preview|start buffer destination reserveMW smelter assembler refinery fabricator OR {command} stop";
            var world=api.WorldStopping;
            ProductionStage Bind(int index,string prefix)
            {
                var id=long.Parse(args[index]);
                var machine=api.GetMachineRecipes(id) ?? throw new ArgumentException($"No machine at {id}");
                var options=machine.Recipes.Select(r=>api.RecipeCatalog.Recipes[r])
                    .Where(r=>r.Subtype.StartsWith(prefix,StringComparison.Ordinal)).ToArray();
                if(options.Length!=1 || options[0].Outputs.Length!=1)
                    throw new ArgumentException($"Expected one {prefix} recipe on {id}");
                var recipe=options[0];
                return new(id,recipe.Id,recipe.Outputs[0].Item,10);
            }
            var plate=Bind(5,"Heavy-dutyPlateAssembler");
            var laser=Bind(7,"LaserAssembler");
            var schedule=new ProductionSchedule(cargo.GridId,new(supply,0),new(destination,0),
                [plate,laser,Bind(4,"ItemRecipeSmelterSteelPlate"),Bind(5,"ItemRecipeAssemblerIonChamber"),
                 Bind(4,"ItemRecipeSmelterWire"),Bind(4,"ItemRecipeSmelterSteelTube"),
                 Bind(4,"GoldThreadSmelter"),Bind(6,"MagnesiumBarRefinery")],
                [new("Laser",laser.Product,1,10),new("Heavy plate",plate.Product,1,80)],reserve);
            var preview=await api.RunScheduleAsync(schedule,true,token);
            lock(gate)
            {
                world.ThrowIfCancellationRequested();
                if(args[0]=="preview" && worker!=null) return "Stop the active schedule before previewing a replacement.";
                Stop();
                int version=generation;
                Volatile.Write(ref current,preview);
                if(args[0]=="start" && !preview.Orders.Any(r=>r.Status=="TopologyChanged"))
                    worker=api.ScheduleProduction(schedule,TimeSpan.FromSeconds(1),report=>{
                        lock(gate) if(generation==version) Volatile.Write(ref current,report);
                    });
            }
            return string.Join(", ",preview.Orders.Select(r=>$"{r.Name} {r.Status}"));
        });
    }
}
