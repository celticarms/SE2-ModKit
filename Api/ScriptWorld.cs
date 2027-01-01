namespace SE2ML;

/// <summary>One evaluation on one owned grid. Writes are deferred until evaluation succeeds.</summary>
internal sealed partial class ScriptWorld(ModContext api,BlockProgram host,long grid,bool allowWrites,ScriptStation? station=null)
{
    private readonly List<(int Line,int Column,Func<CancellationToken,Task> Apply)> actions=[];
    private readonly Dictionary<string,long[]> matches=new(StringComparer.OrdinalIgnoreCase);
    private BlockInfo[]? blocks;
    private int calls;
    private int priority=50;
    private readonly long revision=api.Revision(grid);

    private void Check()
    {
        if(!host.Operational || api.GetBlock(host.BlockId)?.GridId!=grid || api.Revision(grid)!=revision ||
           api.Session?.LocalPlayerId is not long viewer || api.GetGridOwnership(grid) is not {CanBuild:true} owner ||
           owner.ViewerId!=viewer || owner.OwnerId!=viewer)throw new InvalidOperationException("Grid changed or owner access lost.");
    }
    private bool Allowed(long id)=>api.GetBlockOwnership(id) is {} access && access.GridId==grid &&
        access.ViewerId==api.Session?.LocalPlayerId && (access.BareBlock || access.UnrestrictedUse==true);
    private Block Target(long id)
    {
        Check();
        if(api.GetBlock(id)?.GridId!=grid || !Allowed(id) || api.Block(id) is not {} block)
            throw new InvalidOperationException("Unavailable block on this grid.");
        return block;
    }
    private long[] Match(string name)
    {
        if(matches.TryGetValue(name,out var found))return found;
        if(matches.Count>=16 || name.Length>128)throw new InvalidOperationException("Discovery limit reached.");
        blocks??=api.GetBlocks().Where(b=>b.GridId==grid && b.Properties!=null && (Allowed(b.Id) || api.GetConnection(b.Id)?.Kind==ConnectionKind.LandingGear))
            .OrderBy(b=>b.Properties!.Min.X).ThenBy(b=>b.Properties!.Min.Y).ThenBy(b=>b.Properties!.Min.Z).ThenBy(b=>b.Id).ToArray();
        bool Is(string? text)=>string.Equals(text,name,StringComparison.OrdinalIgnoreCase);
        return matches[name]=blocks.Where(b=>{
            var device=api.GetDevice(b.Id);
            if(Is("LandingGear"))return api.GetConnection(b.Id)?.Kind==ConnectionKind.LandingGear;
            if(!Allowed(b.Id))return false;
            return Is("*") || Is(b.Properties!.Name) || Is(device?.Name) || Is(device?.Kind.ToString()) ||
                (Is("LCD") && api.GetTextSurface(b.Id)!=null) || (Is("Light") && device?.Light!=null) || (Is("Machine") && api.GetMachineRecipes(b.Id)!=null);
        }).Select(b=>b.Id).ToArray();
    }
    private Guid Definition(string key,bool recipe)
    {
        if(Guid.TryParse(key,out var id) && id!=Guid.Empty)return id;
        if(key.Length is 0 or >128)throw new ArgumentException("Invalid definition name.");
        bool Is(string name)=>string.Equals(key,name,StringComparison.OrdinalIgnoreCase);
        var ids=recipe?api.RecipeCatalog.Recipes.Values.Where(x=>Is(x.Subtype)||Is(x.DisplayName)).Select(x=>x.Id):
            api.RecipeCatalog.Items.Values.Where(x=>Is(x.Subtype)||Is(x.DisplayName)).Select(x=>x.Id);
        var candidates=ids.Take(2).ToArray();
        return candidates.Length==1?candidates[0]:throw new InvalidOperationException("Use a unique definition name or GUID.");
    }
    internal object Invoke(string name,object[] args,int line,int column)
    {
        if(++calls>64)throw new InvalidOperationException("64 device calls per run.");
        Check();
        double N(int i)=>(double)args[i];
        string S(int i)=>(string)args[i];
        long Integer(int i,long min=0,long max=int.MaxValue)=>
            N(i)>=min && N(i)<=max && N(i)==Math.Truncate(N(i))?(long)N(i):throw new ArgumentException("Expected an integer in range.");
        long Id(int i)=>Integer(i,1,9007199254740991);
        int Index(int i)=>(int)Integer(i,0,255);
        object Defer(Func<CancellationToken,Task> action)
        {
            if(!allowWrites)throw new InvalidOperationException("Use RunAsync for device commands.");
            if(actions.Count>=8)throw new InvalidOperationException("Eight commands per run.");
            actions.Add((line,column,action));
            return true;
        }
        if(name=="Count")return (double)Match(S(0)).Length;
        if(name=="Find")
        {
            var ids=Match(S(0));int i=(int)Integer(1);
            return i<ids.Length?(double)ids[i]:throw new InvalidOperationException("No matching block at this index.");
        }
        if(name=="DutyOff")return Defer(ct=>{api.SaveShuttle(Assignment() with {Duty=null,Stock=null});return Task.CompletedTask;});
        if(name=="ResumeShift")return Defer(ResumeShift);
        if(name=="ShuttleCycle")return Defer(ShuttleCycle);
        if(name=="ShuttleReturn")return Defer(ReturnShuttle);
        if(name=="ShuttleRun")return Defer(RunShuttle);
        if(name=="FreightResume")return Defer(FreightResume);
        if(name=="DispatchResume")return Defer(ct=>Dispatch(0,0,default,0,true,ct));
        if(name=="RouteResume")return Defer(ct=>ResumeRoute(host.BlockId,ct));
        long id=Id(0);
        if(name=="DockOwner")return (double)(api.GetDockReservation(id)?.Port??0);
        if(name=="GearLocked")return Gear(id).Attached;
        if(name=="GearReady")return Gear(id).Ready;
        if(name is "GearLock" or "GearRelease")return Defer(ct=>SetGear(id,name=="GearLock",ct));
        var block=Target(id);
        var device=api.GetDevice(id);
        switch(name)
        {
            case "Send":
                if(id==host.BlockId || S(1).Length>256)throw new ArgumentException("Choose another station and up to 256 characters.");
                return Defer(ct=>{
                    Target(id);
                    if(api.GetBlockProgram(id) is not {Operational:true} receiver || receiver.Owner!=api)
                        throw new InvalidOperationException("Receiver unavailable.");
                    api.Deliver(host.BlockId,id,S(1));
                    return Task.CompletedTask;
                });
            case "WorldX":return Location(id).X;
            case "WorldY":return Location(id).Y;
            case "WorldZ":return Location(id).Z;
            case "HasAirSample":return device?.Controller?.AirDensity!=null;
            case "AirDensity":return (double)(device?.Controller?.AirDensity??throw new InvalidOperationException("Missing cockpit air sample."));
            case "InAtmosphere":return (device?.Controller?.AirDensity??throw new InvalidOperationException("Missing cockpit air sample."))>0;
            case "Planet":case "Altitude":
                var air=api.PlanetAltitudeAt(Location(id))??throw new InvalidOperationException("No planet sample.");
                return name=="Planet"?air.Planet:air.MeanAltitude;
            case "Peer":
                var link=api.GetConnection(id);
                return (double)(link?.OtherBlockId??link?.ReadyBlockId??0);
            case "DockRange":case "DockRight":case "DockUp":case "DockBack":case "Closing":
                var guide=api.DockGuidance(id,Id(1))??throw new InvalidOperationException("Two connectors on different grids required.");
                return name switch {"DockRange"=>guide.Range,"DockRight"=>guide.LocalOffset.X,"DockUp"=>guide.LocalOffset.Y,
                    "DockBack"=>guide.LocalOffset.Z,_=>guide.ClosingSpeed};
            case "RouteCount":case "RouteNext":case "RouteAdd":case "RouteClear":case "RouteReset":case "RouteRun":
                if(device?.Controller==null || station==null)throw new InvalidOperationException("Use a cockpit and a live station.");
                if(name=="RouteCount")return (double)station.Route.Points.Length;
                if(name=="RouteNext")return (double)station.Route.Next;
                if(name=="RouteRun")return Defer(ct=>FollowRoute(id,ct));
                return Defer(ct=>{
                    Target(id);
                    ScriptRoute Append(ScriptRoute r)=>r with {Points=[..r.Points,new ScriptWaypoint(new(N(1),N(2),N(3)),N(4))]};
                    station.SaveRoute(name switch {
                        "RouteClear"=>new ScriptRoute([]),
                        "RouteReset"=>station.Route with {Next=0},
                        _=>Append(station.Route)
                    });
                    return Task.CompletedTask;
                });
            case "FlyTo":return Defer(ct=>Flight(id,new(N(1),N(2),N(3)),N(4),ct,
                align:new(new(N(5),N(6),N(7)),new(N(8),N(9),N(10))),combined:true));
            case "FollowTerrain":return Defer(ct=>SurfaceFlight(id,new(N(1),N(2),N(3)),N(4),N(5),false,ct));
            case "Land":return Defer(ct=>SurfaceFlight(id,new(N(1),N(2),N(3)),3,.6,true,ct));
            case "EnergyPercent":return api.ReadFlightEnergy(grid).Percent;
            case "FuelPercent":case "FuelLiters":
                var fuel=api.ReadTankLevel(id)??throw new InvalidOperationException("Choose a gas tank with a known capacity.");
                return name=="FuelPercent"?fuel.Percent:fuel.Liters;
            case "ScanOre":return Defer(ct=>Survey(id,N(1),ct));
            case "OreCount":return (double)LiveStation.Survey.Length;
            case "OreName":case "OreRange":
                var sample=LiveStation.Survey.ElementAtOrDefault(Index(1))??throw new InvalidOperationException("Run ScanOre first and choose a valid result.");
                return name=="OreName"?sample.Name:sample.Distance;
            case "Prospect":return Defer(ct=>Prospect(id,N(1),ct));
            case "TravelSite":return Defer(ct=>TravelSite(id,N(1),ct));
            case "AutoRepair":return Defer(ct=>AutoRepair(id,(int)Integer(1,1,64),ct));
            case "ShiftLeft":return (double)(Assignment().Mission?.Remaining ?? 0);
            case "RepairSupply":return Defer(ct=>{SetRepairSupply(id,Id(1));return Task.CompletedTask;});
            case "FleetDuty":return Defer(ct=>{SetDuty(id,(int)Integer(1,5,3600));return Task.CompletedTask;});
            case "FleetStock":return Defer(ct=>{SetStock(id,Id(1),Definition(S(2),false),(decimal)N(3),(decimal)N(4));return Task.CompletedTask;});
            case "QueueShift":return Defer(ct=>StartShift(id,N(1),N(2),(decimal)N(3),(int)Integer(4,1,120),(int)Integer(5,1,128),ct,true));
            case "FleetShift":return Defer(ct=>FleetShift(id,N(1),N(2),(decimal)N(3),(int)Integer(4,1,120),(int)Integer(5,1,128),ct));
            case "MineShift":return Defer(ct=>StartShift(id,N(1),N(2),(decimal)N(3),(int)Integer(4,1,120),(int)Integer(5,1,128),ct));
            case "ShuttleRoute":return Defer(ct=>ShuttleRoute(id,N(1),(decimal)N(2),(int)Integer(3,1,120),(int)Integer(4,1,32),ct));
            case "ShuttleMine":return Defer(ct=>MineForShuttle(id,N(1),(decimal)N(2),(int)Integer(3,1,120),ct));
            case "ShuttleAssign":return Defer(ct=>{AssignShuttle(id,Id(1),Id(2),Id(3),Id(4),Definition(S(5),false),N(6));return Task.CompletedTask;});
            case "ShuttleCare":return Defer(ct=>{SetCare(id,Id(1),N(2),Id(3),Id(4));return Task.CompletedTask;});
            case "ShuttleStatus":return Assignment().Status;
            case "ShuttleResolve":case "ShuttleReset":return Defer(ct=>{
                var assigned=Assignment();
                if(name=="ShuttleReset"){
                    if(assigned.Status=="Review" || assigned.Status=="Service" || api.GetConnectorPair(Locate(assigned.Port))!=null)
                        throw new InvalidOperationException("Resolve the trip and undock first.");
                    api.SaveShuttle(assigned with {Trip=null,Serviced=false,Origin=null,Returning=false,Mission=null});
                }else{
                    if(assigned.Status!="Review")throw new InvalidOperationException("No transfer to review.");
                    api.SaveShuttle(assigned with {Trip=assigned.Trip! with {Next=(int)Integer(1,0,1),CheckTransfer=false}});
                }
                return Task.CompletedTask;
            });
            case "MineOrder":return Defer(ct=>{Target(id);api.SetMiningOrder(S(1),Definition(S(2),false),(decimal)N(3),(int)Integer(4,0,100));return Task.CompletedTask;});
            case "OreDue":return (double)(api.MiningOrders.SingleOrDefault(j=>j.Name==S(1))?.RemainingKg??-1);
            case "MineLoop":return Defer(ct=>MineCycles(id,Id(1),S(2),N(3),(decimal)N(4),(int)Integer(5,1,120),(int)Integer(6,1,32),0,0,ct));
            case "MineBuffered":case "MineFleet":return Defer(ct=>MineCycles(id,Id(1),null,N(2),(decimal)N(3),(int)Integer(4,1,120),(int)Integer(5,1,32),Id(6),Id(7),ct,name=="MineBuffered"?Id(8):0));
            case "FeedBuffer":return Defer(ct=>FeedOre(id,Id(1),Id(3),ct,Definition(S(2),false)));
            case "FeedOre":return Defer(ct=>FeedOre(id,Id(1),Id(2),ct));
            case "Excavate":return Defer(ct=>Excavate(id,Id(1),S(2),N(3),(decimal)N(4),(int)Integer(5,1,120),ct));
            case "Mine":return Defer(ct=>api.MineAsync(id,(decimal)N(1),(int)Integer(2,1,120),ct));
            case "Refuel":return Defer(ct=>Service(id,Id(1),N(3),(int)Integer(4,1,300),ct,Id(2)));
            case "Service":return Defer(ct=>Service(id,Id(1),N(2),(int)Integer(3,1,300),ct));
            case "ReserveHome":return Defer(ct=>{
                Target(id);
                if(api.GetShipController(id)==null || LiveStation.Home==null)throw new InvalidOperationException("Set a cockpit home first.");
                homeCockpit=id;
                reserve=new(Integer(1,0,9007199254740991),N(2),N(3));
                CheckReserve();
                return Task.CompletedTask;
            });
            case "Traffic":return api.FleetConflict(grid);
            case "LandNear":return Defer(ct=>SurfaceFlight(id,new(N(1),N(2),N(3)),3,.6,true,ct,near:true));
            case "PostJob":return Defer(ct=>{
                Target(id);PostJob(S(1),Id(2),Id(3),Index(4),Definition(S(5),false),(decimal)N(6),(int)Integer(7,0,100));
                return Task.CompletedTask;
            });
            case "JobPriority":case "JobCancel":return Defer(ct=>{Target(id);EditJob(S(1),name=="JobCancel"?null:(int)Integer(2,0,100));return Task.CompletedTask;});
            case "JobStatus":return api.FleetJobs.FirstOrDefault(x=>x.Name==S(1))?.Status??"Unknown";
            case "JobResolve":return Defer(ct=>{ResolveJob(S(1),Integer(2,0,1)==1);return Task.CompletedTask;});
            case "Dispatch":return Defer(ct=>Dispatch(id,Id(1),new(Id(2),Index(3)),N(4),false,ct));
            case "Unload":return Defer(ct=>Unload(id,Id(1),new(Id(2),Index(3)),new(Id(4),Index(5)),ct));
            case "FreightNext":return (double)LiveStation.Freight.Next;
            case "FreightClear":return Defer(ct=>{
                Target(id);
                if(LiveStation.Freight.CheckTransfer)throw new InvalidOperationException("Inspect the last transfer first.");
                LiveStation.SaveFreight(new([]));return Task.CompletedTask;
            });
            case "FreightResolve":return Defer(ct=>{
                Target(id);
                var plan=LiveStation.Freight;
                if(!plan.CheckTransfer)throw new InvalidOperationException("No transfer awaiting review.");
                LiveStation.SaveFreight(plan with {Next=plan.Next+(int)Integer(1,0,1),CheckTransfer=false});
                return Task.CompletedTask;
            });
            case "FreightAdd":return Defer(ct=>{
                Target(id);Target(Id(1));Target(Id(3));
                var plan=LiveStation.Freight;
                var stop=new FreightStop(Address(Id(1)),Address(Id(2)),Address(Id(3)),Index(4),Address(Id(5)),Index(6),Definition(S(7),false),(decimal)N(8));
                LiveStation.SaveFreight(plan with {Stops=[..plan.Stops,stop]});return Task.CompletedTask;
            });
            case "FreightRun":return Defer(ct=>FreightRun(id,N(1),ct));
            case "Priority":return Defer(ct=>{Target(id);priority=(int)Integer(1,0,100);return Task.CompletedTask;});
            case "ReserveDock":return Defer(ct=>api.ReserveDockAsync(id,Id(1),priority,(int)Integer(2,1,300),ct));
            case "ReleaseDock":return Defer(ct=>{Target(id);api.ReleaseDock(id,Id(1));return Task.CompletedTask;});
            case "CargoStop":return Defer(ct=>Deliver(id,Id(1),Id(2),new(Id(3),Index(4)),new(Id(5),Index(6)),
                Definition(S(7),false),(decimal)N(8),ct,true));
            case "Deliver":return Defer(ct=>Deliver(id,Id(1),Id(2),new(Id(3),Index(4)),new(Id(5),Index(6)),
                Definition(S(7),false),(decimal)N(8),ct));
            case "Corridor":return Defer(ct=>SurfaceFlight(id,new(N(1),N(2),N(3)),N(4),N(6),false,ct,N(5)));
            case "EmergencyLand":return Defer(ct=>SurfaceFlight(id,Location(id),3,.6,true,ct,emergency:true));
            case "DockAlign":return Defer(ct=>Flight(id,default,.35,ct,Id(1),Id(2),moving:true,automatic:true));
            case "LandLock":return Defer(ct=>LandLock(id,Id(1),new(N(2),N(3),N(4)),ct));
            case "SetHome":return Defer(ct=>{
                Target(id);
                if(api.GetShipController(id)==null)throw new InvalidOperationException("Choose a cockpit.");
                LiveStation.SaveHome(new(Location(id),N(1)));return Task.CompletedTask;
            });
            case "ReturnHome":return Defer(ct=>ReturnHome(id,N(1),ct));
            case "DockMoving":return Defer(ct=>Flight(id,default,.35,ct,Id(1),Id(2),moving:true));

            case "Align":return Defer(ct=>Flight(id,default,1,ct,align:new(new(N(1),N(2),N(3)),new(N(4),N(5),N(6)))));
            case "Track":return Defer(ct=>Flight(id,new(N(2),N(3),N(4)),N(5),ct,track:Id(1),seconds:(int)Integer(6,1,60)));
            case "Navigate":
                return Defer(ct=>Flight(id,new(N(1),N(2),N(3)),N(4),ct));
            case "Speed":return api.GetGrid(grid)?.Physics?.Speed??throw new InvalidOperationException("Physics unavailable.");
            case "Brake":return Defer(ct=>Flight(id,default,1,ct,brake:true));
            case "AutoDock":return Defer(ct=>Flight(id,default,.35,ct,Id(1),Id(2)));
            case "Gyro":return Defer(ct=>Flight(id,default,1,ct,turn:new(N(1),N(2),N(3))));
            case "Name":return device?.Name??block.Name;
            case "Sensor":return device?.Sensor?.Active??throw new InvalidOperationException("Expected a sensor.");
            case "Brightness":return (double)(device?.Light?.Brightness??throw new InvalidOperationException("Expected a lamp."));
            case "Position":return (double)(device?.Piston?.Position??api.GetConnection(id)?.Hinge?.Angle??
                throw new InvalidOperationException("Expected a piston or rotary joint."));
            case "Amount":
                var bin=api.GetInventory(new(id,Index(1)))??throw new InvalidOperationException("Inventory unavailable.");
                var item=Definition(S(2),false);
                return (double)bin.Items.Where(x=>x.Definition==item).Sum(x=>x.Amount);
            case "Queued":
                var recipe=Definition(S(1),true);
                var state=api.GetMachineRecipes(id)?.State??throw new InvalidOperationException("Queue unavailable.");
                return (double)state.Queue.Where(x=>x.Recipe==recipe).Sum(x=>(long)x.Batches);
            case "Light":
                if(device?.Light is not {} light || N(1)<0 || N(1)>light.Spec.MaximumBrightness)
                    throw new ArgumentException("Invalid lamp or brightness.");
                return Defer(async ct=>{
                    if(!await Target(id).TrySetLightAsync(new(Brightness:(float)N(1)),ct).ConfigureAwait(false))
                        throw new InvalidOperationException("Lamp refused change.");
                });
            case "Drive":
                var time=TimeSpan.FromMilliseconds(Integer(2,100,2000));
                if(!float.IsFinite((float)N(1)) || api.GetConnection(id)?.Attached!=true ||
                    (N(1)!=0 && !block.AllowsSpeed((float)N(1))))throw new ArgumentException("Joint unavailable or speed outside limits.");
                return Defer(async ct=>{
                    if(!await Target(id).DriveJointAsync((float)N(1),time,ct).ConfigureAwait(false))
                        throw new InvalidOperationException("Joint refused motion.");
                });
            case "Queue":
                var key=Definition(S(1),true);int batches=(int)Integer(2,1,100);
                if(api.GetMachineRecipes(id)?.Recipes.Contains(key)!=true)throw new ArgumentException("Recipe unsupported.");
                return Defer(async ct=>{
                    var queue=await Target(id).ReadQueueAsync(ct).ConfigureAwait(false);
                    if(queue==null || await Target(id).AppendAsync(queue,key,batches,ct).ConfigureAwait(false)==null)
                        throw new InvalidOperationException("Queue changed or request refused.");
                });
            case "Transfer":
                InventoryKey from=new(id,Index(1)),to=new(Id(2),Index(3));
                Target(to.BlockId);
                var type=Definition(S(4),false);
                if(from==to || N(5)<=0 || N(5)>1000000 || (decimal)N(5)<=0)throw new ArgumentException("Invalid transfer.");
                decimal amount=(decimal)N(5);
                return Defer(async ct=>{
                    var stock=await api.ReadGridLogisticsAsync(grid,ct).ConfigureAwait(false);
                    Target(id);Target(to.BlockId);
                    var result=await stock.TransferCoreAsync(from,to,type,amount,true,false,ct).ConfigureAwait(false);
                    if(result.Moved!=amount)throw new InvalidOperationException($"Moved {result.Moved}/{amount}. {result.Steps.FirstOrDefault()?.Status}");
                });
            default:return ShipCall(name,args,id,device,Defer);
        }
    }
    internal async Task ApplyAsync(CancellationToken token)
    {
        int done=0;
        foreach(var command in actions)
        {
            token.ThrowIfCancellationRequested();
            try{await command.Apply(token).ConfigureAwait(false);done++;}
            catch(Divert)
            {
                var speed=reserve!.Speed;
                reserve=null;
                api.Log($"Reserve reached on grid {grid}. Cancelling remaining commands and returning home.");
                try{await ReturnHome(homeCockpit,speed,token);}
                catch(Exception e) when(e is not OperationCanceledException)
                {throw new BlockScriptError(command.Line,command.Column,$"Reserve diversion failed. {e.Message}");}
                return;
            }
            catch(Exception e) when(e is not OperationCanceledException)
            {throw new BlockScriptError(command.Line,command.Column,$"{done} prior commands applied. {e.Message}");}
        }
    }
}
