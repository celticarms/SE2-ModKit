using SE2ML;
using SE2ML.Tools;

internal static class OperationsProbe
{
    internal static async Task Check(ModContext api,Block block,Action tick,Commands console)
    {
        if(RouteStep.Fit(10,5,2,false)!=2 || RouteStep.Fit(10,5,2,true)!=2.5m ||
            RouteStep.Fit(1,5,2,true)!=1 || RouteStep.Fit(1,-1,1,true)!=0)
            throw new Exception("Route capacity limits.");
        var id=block.Id;
        var device=DeviceAccess.Current[id];
        ColliderBox plate=new(default,new(3,.32,4));
        if(Block.Approach([plate],0) is not {axis:1,sign:-1} ||
           Block.Approach([plate,plate],0)!=null ||
           Block.Approach([plate,new(new(0,-.32,0),plate.Size)],0) is not {axis:1,sign:1})
            throw new Exception("Compound face isolation");
        try{await block.ProbeCompoundAsync([new(default,new(double.NaN,1,1))]);throw new Exception("Invalid collider accepted");}
        catch(ArgumentException){}
        var program=new SignalSequence(new(0,new(255,0,0),0),new(2,new(0,0,255),1,2,360));
        var midpoint=program.Sample(1);
        if(midpoint.Brightness!=.5f || midpoint.Color!=new HudColor(128,0,128) ||
            midpoint.Degrees!=180 || midpoint.Travel!=1 || program.Sample(4).Degrees!=360)
            throw new Exception("Light and motion interpolation");
        try{_ =new SignalSequence(new(0,default,0),new(1,default,1,0,float.NaN));throw new Exception("Nonfinite angle");}
        catch(ArgumentException){}
        try{await block.ServiceModuleAsync(0,new(id+1,0),ModuleAction.Replace);throw new Exception("Missing spare");}
        catch(ArgumentException){}
        try{await block.ObserveImpactAsync(block,TimeSpan.FromSeconds(3));throw new Exception("Self impact");}
        catch(ArgumentException){}
        int fired=0;
        try{
            DeviceAccess.Current[id]=device with {Kind=DeviceKind.Timer};
            using(var listener=api.OnTimer(id,hit=>{fired++;api.Publish(hit);})){
                api.Publish(new TimerActivation(id+1,false));
                api.Publish(new TimerActivation(id,false));
            }
            api.Publish(new TimerActivation(id,false));
            if(fired!=1)throw new Exception("Timer identity, recursion or disposal failure");
        }finally{DeviceAccess.Current[id]=device;}
        var startCharge=new BatteryReading(3,6,2);
        var load=new BatteryLoad(TimeSpan.FromMinutes(30),2,startCharge,startCharge with {CurrentMWh=2},2);
        if(load.DeliveredMWh!=1 || load.AverageOutputMW!=2)throw new Exception("Battery energy accounting");
        try{await block.GrindAsync(new(id,0),.2f,false);throw new Exception("Self salvage accepted");}
        catch(ArgumentException){}
        try{await block.WeldAsync(new(id+1,0),float.NaN);throw new Exception("Non-finite weld accepted");}
        catch(ArgumentException){}
        var item=Guid.NewGuid();
        var queue=new QueueSnapshot(id,new(item,1),[]);
        var source=new InventoryKey(id,0);
        var dest=new InventoryKey(id+1,0);
        var changes=new List<BlockUpdate>();
        using var sub=block.Watch(changes.Add,1);
        Operations.Queue=(_,request,_)=>{
            if(request!=null)
            {
                if(!request.Expected.Matches(queue)) return Task.FromResult<QueueSnapshot?>(null);
                queue=queue with { Waiting=request.Remove is int index ? queue.Waiting.RemoveAt(index) :
                    queue.Waiting.Add(request.Append!.Value) };
            }
            return Task.FromResult<QueueSnapshot?>(queue);
        };
        Operations.Route=(request,_)=>Task.FromResult(new RouteResult(request.Amount,request.Preview,
            [new(request.Targets[0],request.Preview?0:1,request.Preview?"Connected":"Moved"){MassLimitedAmount=1}]));
        Operations.Hud=(_,_,expected,value,_)=>{
            if(DeviceAccess.Current[id].ShowOnHud!=expected) return Task.FromResult(false);
            DeviceAccess.Current[id]=device with { ShowOnHud=value };
            return Task.FromResult(true);
        };
        try
        {
            var start=await block.ReadQueueAsync()??throw new Exception();
            var next=await block.AppendAsync(start,item,2)??throw new Exception();
            if(await block.AppendAsync(start,item)!=null || next.Waiting.Single().Batches!=2 ||
                (await block.CancelWaitingAsync(next,0))?.Active!=start.Active || queue.Waiting.Length!=0)
                throw new Exception("Stale queue or active batch changed.");
            if((await api.RouteAsync(source,[dest],item,2)).Moved!=0 ||
                (await api.RouteAsync(source,[dest],item,2,false)).Remaining!=1)
                throw new Exception("Route accounting.");
            var overflow=new InventoryKey(id+2,0);
            var priority=new[]{dest,overflow,new InventoryKey(id+3,0)};
            var plan=await api.DistributeAsync(source,priority,item,2);
            var delivered=await api.DistributeAsync(source,priority,item,2,false);
            if(plan.Allocated!=2 || plan.Moved!=0 || plan.Remaining!=0 || plan.Steps.Length!=2 ||
                plan.Steps[0].Destination!=dest || plan.Steps[1].Destination!=overflow ||
                delivered.Moved!=2 || delivered.Steps.Length!=2 || delivered.Remaining!=0)
                throw new Exception("Conveyor priority or overflow accounting.");
            try { await api.RouteAsync(source,[dest,dest],item,1); throw new Exception("Duplicate accepted."); }
            catch(ArgumentException) { }
            if(!await block.TrySetHudAsync(false,true) || await block.TrySetHudAsync(false,true))
                throw new Exception("Stale property.");
            tick(); tick();
            if(changes.Count!=1 || changes[0].Changes!=BlockChanges.Device ||
                !TerminalService.Describe(id).Any(r=>r.Tab=="Diagnostics") ||
                !(await console.Execute($"SdkProbe-debug inspect {id}")).Contains("HUD True"))
                throw new Exception("Block watcher, custom tab or debugger.");
            Console.WriteLine("Queue concurrency, route preview, property checks, watch, tab and inspector passed.");
        }
        finally
        {
            DeviceAccess.Current[id]=device;
            Operations.Queue=null;
            Operations.Route=null;
            Operations.Hud=null;
        }
    }
}
