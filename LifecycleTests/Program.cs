using FleetOps;
using FreightOps;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using SE2ML;

{
    int[] Neighbors(int node)=>node switch { 0=>[1,2],1=>[0,3],2=>[4],3=>[4],_=>[] };
    Check(ConveyorSearch.Shortest(0,4,Neighbors,default).SequenceEqual([0,2,4]));
    Check(ConveyorSearch.Shortest(4,0,Neighbors,default).Length==0);
    Check(ConveyorSearch.Shortest(0,0,Neighbors,default).SequenceEqual([0]));
    Check(ModContext.DivideBatches(9,2,3,5).SequenceEqual([2,2,1]));
    Check(ModContext.DivideBatches(100,1,2,3).SequenceEqual([3,3]));
    Check(ModContext.DivideBatches(-1,1,2,3).SequenceEqual([0,0]));
    ConnectionInfo left=new(1,2,ConnectionKind.Connector,true,3,4);
    ConnectionInfo right=new(3,4,ConnectionKind.Connector,true,1,2);
    Check(ConnectorPair.Match(left,right)==new ConnectorPair(1,3,2,4));
    Check(ConnectorPair.Match(left,right with {OtherBlockId=99})==null);
    Check(ConnectorPair.Match(left,right with {Attached=false})==null);
    Check(ConnectorPair.Match(left,right with {GridId=2})==null);
    ResourceInput load=new("Electricity",4,1,1);
    Check(ModContext.ResourceHold(4,1,[load])==null);
    Check(ModContext.ResourceHold(3,1,[load])=="PowerReserve");
    Check(ModContext.ResourceHold(null,1,[load])=="NoPowerSample");
    Check(ModContext.ResourceHold(9,1,[load with {Current=0}])=="UnderSupplied");
    Check(ModContext.ResourceHold(9,1,[new("Electricity",4,0,0,false)])=="UnderSupplied");
    var ore=Guid.NewGuid();
    var bar=Guid.NewGuid();
    var part=Guid.NewGuid();
    ProductionSchedule testPlan=new(1,new(2,0),new(3,0),[new(4,Guid.NewGuid(),part),new(5,Guid.NewGuid(),bar)],
        [new("part",part,1,10),new("bar",bar,1,80)]);
    Check(testPlan.Ranked()[0].Product==bar);
    var supplier=new ProductionSupplier(new(9,8,2,1),new(10,0),[ore],[],1);
    (testPlan with {Supplier=supplier}).Ranked();
    bool wrongDirection=false;
    try { (testPlan with {Supplier=supplier with {Dock=new(8,9,1,2)}}).Ranked(); }
    catch(ArgumentException){wrongDirection=true;}
    Check(wrongDirection);
    Check(ModContext.SupplierShare(16,0,1,2)==8);
    Check(ModContext.SupplierShare(16,10,2,2)==4);
    Check(ModContext.SupplierShare(1,2,1,2)==0);
    var extraSource=supplier with {Dock=new(12,13,3,1),Buffer=new(14,0),AutoDetect=true};
    ConnectorPair rerouted=new(30,31,3,1);
    Check(ModContext.SelectDock(extraSource,null,[new(30,31,8,1),rerouted])==rerouted);
    Check(ModContext.SelectDock(extraSource,null,[new(30,31,3,4)])==null);
    Check(ModContext.SelectDock(extraSource with {AutoDetect=false},null,[rerouted])==null);
    Check(ModContext.SelectDock(extraSource,extraSource.Dock,[rerouted])==extraSource.Dock);
    var multi=testPlan with {Supplier=supplier,Suppliers=[extraSource]};
    Check(multi.Ranked().Length==2 && multi.Sources.Count()==2);
    bool duplicateSource=false;
    try{(multi with {Suppliers=[supplier]}).Ranked();}catch(ArgumentException){duplicateSource=true;}
    Check(duplicateSource);
    BlockInfo Site(int number,long grid)=>new(number,grid,part,"test")
        {GridName=grid==1?"Home":"Supplier",Properties=new("Test",new(number,0,0),default,1,1,1)};
    BlockInfo[] sites=[Site(1,1),Site(2,1),Site(3,1),Site(4,2),Site(5,2)];
    ProductionAddress Addr(int index)=>ProductionAddress.Capture(sites[index]);
    SavedSchedule savedPlan=new(new(Addr(0),0),new(Addr(0),0),[new(Addr(1),bar,part,1)],
        [new("Part",part,2)],1,false,new(Addr(3),Addr(2),new(Addr(4),0),[ore],[],1),true);
    var moreSites=sites.Append(Site(6,3) with {GridName="Other"}).ToArray();
    var secondAddr=ProductionAddress.Capture(moreSites[^1]);
    var savedMulti=savedPlan with { Suppliers=[new(secondAddr,Addr(2),new(secondAddr,0),[ore],[],0){AutoDetect=true}] };
    var rebound=System.Text.Json.JsonSerializer.Deserialize<SavedSchedule>(System.Text.Json.JsonSerializer.Serialize(savedMulti))!.Resolve(moreSites);
    Check(rebound?.Sources.Count()==2 && rebound.Suppliers.Single().AutoDetect && rebound.Suppliers[0].Dock.LocalGrid==3);
    Check(savedMulti.Resolve(sites)?.Sources.Single().Dock.LocalGrid==2);
    Check(savedMulti.Resolve(moreSites,(_,s)=>s.Dock.LocalGrid!=3)?.Sources.Count()==1);
    Check(savedMulti.Resolve(moreSites,(_,s)=>s.Dock.LocalGrid!=2)==null);
    Check(savedMulti.Resolve([..moreSites,moreSites[^1] with {Id=77}])?.Sources.Count()==1);
    var autoOnly=savedMulti with {Supplier=null,RequirePhysicalPath=true};
    Check(autoOnly.Paused && autoOnly.Resolve(sites) is {RequirePhysicalPath:true,Suppliers.Length:0});
    Check(autoOnly.Resolve(moreSites.Select(b=>b with {Id=b.Id+200,GridId=b.GridId+30}).ToArray())
        ?.Sources.Single().Dock==new ConnectorPair(206,203,33,31));
    Check(autoOnly.Resolve(moreSites.Where(b=>b.Id!=1).ToArray())==null);
    Check(!ModContext.DockChanges([rerouted],[rerouted]).Any());
    Check(ModContext.DockChanges([rerouted],[extraSource.Dock]).SequenceEqual(
        new[]{new DockChange(rerouted,false),new DockChange(extraSource.Dock,true)}));
    Check(ModContext.DockChanges([rerouted,extraSource.Dock],[extraSource.Dock,rerouted]).Count()==0);
    var offline=ModContext.MarkOffline(new ProductionReport(1,1,0,[
        new("A",1,2,4,"MissingInput",Product:ore),new("B",1,1,5,"MissingInput",Product:bar),
        new("C",1,3,3,"Satisfied",Product:ore)]),[ore]);
    Check(offline.Orders[0].Status=="SupplierOffline" && offline.Orders[0].Stored==2 &&
        offline.Orders[1].Status=="MissingInput" && offline.Orders[2].Status=="Satisfied");
    foreach(var module in new ProductionUpgrade[]{new(UpgradeSlot.Speed,1.5m),new(UpgradeSlot.Yield,2),new(UpgradeSlot.Power,.75m)})
        module.Validate();
    foreach(var module in new ProductionUpgrade[]{new(UpgradeSlot.Speed,1),new(UpgradeSlot.Yield,11),new(UpgradeSlot.Power,0),new(UpgradeSlot.Power,1),new((UpgradeSlot)99,2)})
    {
        bool invalidFactor=false;
        try{module.Validate();}catch(ArgumentOutOfRangeException){invalidFactor=true;}
        Check(invalidFactor);
    }
    Check(ModContext.DivideByOutput(6,[2,1],4).SequenceEqual(new[]{2,2}));
    Check(ModContext.DivideByOutput(2,[2,1],4).SequenceEqual(new[]{1,0}));
    Check(ModContext.DivideByOutput(12,[2,2],2).SequenceEqual(new[]{2,2}));
    ResourceReadings samples=new(12,[new("Hydrogen",10,5,3)],[new(ore,"Water",3,4,6)]);
    Check(samples.Same(new(12,[new("Hydrogen",10,5,3)],[new(ore,"Water",3,4,6)])));
    Check(!samples.Same(samples with { Outputs=[] }) && !samples.Same(samples with {Inputs=[]}));
    var addon = new ModContext("TestLibrary",_=>{});
    foreach(var command in new[]{"AutoRepair(1,2);","DispatchResume();","RouteResume();"})
    {
        try { BlockScript.Compile(command);Check(false); } catch(BlockScriptError) {}
    }
    using var fleetLibrary = addon.RegisterScriptLibrary(FleetOps.Entry.Commands,_=>true);
    using var schedulerLibrary = addon.RegisterScriptLibrary(FreightOps.Entry.Commands,_=>true);
    using var pilotLibrary = addon.RegisterScriptLibrary(RoutePilot.Entry.Commands,_=>true);
    try { using var duplicate=addon.RegisterScriptLibrary(RoutePilot.Entry.Commands,_=>true);Check(false); } catch(ArgumentException) {}
    try { using var builtin=addon.RegisterScriptLibrary([new("FlyTo","")],_=>true);Check(false); } catch(ArgumentException) {}
    var counter=BlockScript.Compile("double n=0; while(n<3){n=n+1;} if(n==3){Storage=Argument;} else {Storage=\"bad\";} Echo(Storage);");
    Check(counter.Run(new("ok")).Output=="ok");
    Check(BlockScript.Compile("let a=2+3*4; console.log(a);",BlockLanguage.JavaScript).Run(new()).Output=="14");
    Check(BlockScript.Compile("x = Argument\nprint(x)",BlockLanguage.Python).Run(new("P")).Output=="P");
    Check(BlockScript.Compile("let x = Grid\nprintfn \"%s\" x",BlockLanguage.FSharp).Run(new(Grid:"F")).Output=="F");
    foreach(var badCode in new[]{"while(true){}","Echo(1/0);","Echo(\"oops);","System.IO.File.Delete(\"x\");","Storage=1;",
            "while(true){Storage=Storage+Storage;}","while(true){Echo(\"x\");}",new string('x',4097),"Echo("+new string('(',40)+"1);"})
    {
        bool caught=false;
        try{BlockScript.Compile(badCode).Run(new(Storage:"x"));}
        catch(BlockScriptError error){caught=error.Line==1 && error.Column>0;}
        Check(caught);
    }
    try {BlockScript.Compile("Echo(1);\nEcho(Bad);");Check(false);}
    catch(BlockScriptError error){Check(error.Line==2 && error.Column==6);}
    try {counter.Run(new(),1);Check(false);}catch(BlockScriptError){}
    try {counter.Run(new(),token:new CancellationToken(true));Check(false);}catch(OperationCanceledException){}
    Check(BlockScript.Compile("n = 0\nwhile n < 3:\n    n = n + 1\nif n == 3:\n    print(n)\nelse:\n    print(0)",BlockLanguage.Python).Run(new()).Output=="3");
    Check(BlockScript.Compile("let mutable n = -1\nwhile n < 2 do\n    n <- n + 1\nif n = 2 then\n    printfn \"%s\" Grid\nelse\n    printfn \"%s\" Argument",BlockLanguage.FSharp).Run(new(Grid:"rig")).Output=="rig");
    BlockScript.Compile("if Sensor(Find(\"Sensor\",0)):\n    Light(Find(\"Light\",0),1)",BlockLanguage.Python);
    BlockScript.Compile("Drive(Find(\"Piston\",0),-0.5,500); Queue(1,\"recipe\",2); Transfer(1,0,2,0,\"item\",1);");
    foreach(var (code,language) in new[]{("if True:\nprint(0)",BlockLanguage.Python),("let a = 1\na <- 2",BlockLanguage.FSharp),
        ("while True:\n    print(0)",BlockLanguage.Python),("Echo(Find(1,0));",BlockLanguage.CSharp),
        ("Drive(1,1);",BlockLanguage.CSharp),("Echo(Sensor(0));",BlockLanguage.CSharp)})
    {
        try{BlockScript.Compile(code,language).Run(new());Check(false);}catch(BlockScriptError){}
    }
    foreach(var (language,code) in new[]{
        (BlockLanguage.CSharp,"var b=Find(\"Battery\",0); LCD(Find(\"LCD\",0),0,\"Charge \" + Charge(b)); SetMode(b,\"auto\");"),
        (BlockLanguage.JavaScript,"let t=Find(\"Timer\",0); Delay(t,2); Timer(t,\"start\"); console.log(Remaining(t));"),
        (BlockLanguage.Python,"if Ready(1):\n    Dock(1, \"connect\")\nelse:\n    Airlock(3,4,\"seal\")"),
        (BlockLanguage.FSharp,"Cockpit(1,true,false)\nThrust(2,0.1)")})
        BlockScript.Compile(code,language);
    foreach(string code in new[]{"Cockpit(1,0,1);","LCD(1,0,10);","Dock(1,true);","Airlock(1,2);","Timer(1);","Thrust(1,\"a\");"})
    {
        try{BlockScript.Compile(code);Check(false);}catch(BlockScriptError){}
    }
    Check(BlockScript.Compile("Echo(Trigger+\" \"+SourceId+\" \"+Format(30.043,1));")
        .Run(new(Trigger:"Timer"){SourceId=123}).Output=="Timer 123 30.0");
    try{BlockScript.Compile("Echo(Format(1,99));").Run(new());Check(false);}catch(BlockScriptError){}
    Console.WriteLine("Ship and LCD call signatures passed in four script profiles.");
    BlockScript.Compile("var c=Find(\"Cockpit\",0); if(HasAirSample(c)){ Echo(AirDensity(c)); } Navigate(c,WorldX(c),WorldY(c),WorldZ(c),1);");
    BlockScript.Compile("Send(1,\"ready\")\nprint(DockRange(2,Peer(2)))",BlockLanguage.Python);
    BlockScript.Compile("console.log(Planet(1)); console.log(InAtmosphere(1));",BlockLanguage.JavaScript);
    BlockScript.Compile("let altitude = Altitude(1)\nSend(2,Format(altitude,1))",BlockLanguage.FSharp);
    foreach(string bad in new[]{"Navigate(1,0,0);","Send(1,2);","DockRange(1);","AirDensity(\"seat\");"})
    {
        try{BlockScript.Compile(bad);Check(false);}catch(BlockScriptError){}
    }
    var trace=new List<(int,string)>();
    var result353=BlockScript.Compile("var n=2;\nEcho(n+1);").Run(new(){Trace=(line,value)=>trace.Add((line,value))});
    Check(result353.Output=="3" && trace.SequenceEqual(new[]{(1,"n = 2"),(2,"Output = 3")}));
    Check(FlightMath.ApproachSpeed(3,1,20)==3);
    Check(FlightMath.ApproachSpeed(3,1,.2)<.17);
    Check(FlightMath.ApproachSpeed(3,.04,1)==.2);
    Check(FlightMath.ApproachSpeed(3,1,0)==0);
    Console.WriteLine("Flight corrections, messages and debugger trace passed.");
    Check(FlightMath.Sweep(new(0,0,-5),new(0,0,-10),new(1,1,1)));
    Check(!FlightMath.Sweep(new(3,0,-5),new(0,0,-10),new(1,1,1)));
    Check(!FlightMath.Sweep(new(0,0,5),new(0,0,-10),new(1,1,1)));
    BlockScript.Compile("Brake(1); Gyro(1,0,0.1,0); AutoDock(1,2,3); Echo(Speed(1));");
    BlockScript.Compile("print(Speed(1))\nBrake(1)",BlockLanguage.Python);
    BlockScript.Compile("Gyro(1,0,0.1,0)",BlockLanguage.FSharp);
    BlockScript.Compile("AutoDock(1,2,3);",BlockLanguage.JavaScript);
    Console.WriteLine("Flight commands and swept grid intersections passed.");
    var axes355=new GridInfo(1,"ship",default,1,false,default,new(1,0,0),new(0,1,0),new(0,0,1));
    Check(Guidance.Error(axes355,new(new(0,0,-1),new(0,1,0)))==default);
    Check(Math.Abs(Guidance.Error(axes355,new(new(-1,0,0),new(0,1,0))).Y-Math.PI/2)<1e-5);
    Check(Math.Abs(Guidance.Error(axes355,new(new(0,0,-1),new(-1,0,0))).Z-Math.PI/2)<1e-5);
    Check(Math.Abs(Guidance.Error(axes355,new(new(0,1,0),new(0,0,1))).X-Math.PI/2)<1e-5);
    Check(Guidance.GravityMargin(new(0,-10,0),[0,0,12,0,0,0])==1.2);
    Check(Guidance.GravityMargin(new(0,10,0),[0,0,12,0,0,0])==0);
    try{Guidance.Error(axes355,new(new(0,0,-1),new(0,0,1)));Check(false);}catch(ArgumentException){}
    try{new ScriptRoute([],1).Validate();Check(false);}catch(ArgumentException){}
    try{new ScriptRoute([new(default,6)]).Validate();Check(false);}catch(ArgumentException){}
    BlockScript.Compile("RouteClear(1);RouteAdd(1,1,2,3,1);RouteRun(1);Echo(RouteNext(1));");
    BlockScript.Compile("Align(1,0,0,-1,0,1,0)",BlockLanguage.FSharp);
    BlockScript.Compile("Track(1,2,0,10,0,1,5);",BlockLanguage.JavaScript);
    BlockScript.Compile("print(RouteCount(1))\nRouteReset(1)",BlockLanguage.Python);
    Console.WriteLine("Orientation, lift margin, route validation and tracking signatures passed.");
    BlockScript.Compile("FlyTo(1,3,2,1,0.5,0,0,-1,0,1,0);RouteResume();");
    BlockScript.Compile("DockMoving(1,2,3)",BlockLanguage.FSharp);
    BlockScript.Compile("FollowTerrain(1,2,3,4,6,1)\nLand(1,2,3,4)",BlockLanguage.Python);
    BlockScript.Compile("RouteResume();",BlockLanguage.JavaScript);
    var checkpoint=new ScriptRoute([new(default,1),new(new(1,0,0),1)],1)
        {CockpitCell=new(-7,0,8),CockpitDefinition=Guid.NewGuid()};
    var resumed=System.Text.Json.JsonSerializer.Deserialize<ScriptRoute>(
        System.Text.Json.JsonSerializer.Serialize(checkpoint))!.Validate();
    Check(resumed.Next==1 && resumed.CockpitCell==checkpoint.CockpitCell &&
        resumed.CockpitDefinition==checkpoint.CockpitDefinition && resumed.Points.SequenceEqual(checkpoint.Points));
    Console.WriteLine("Combined flight, surface commands, moving docking and route checkpoint round trip passed.");
    BlockScript.Compile("DockAlign(1,2,3); GearRelease(4); GearLock(4); Echo(GearLocked(4));");
    BlockScript.Compile("SetHome(1,15)\nReturnHome(1,2)",BlockLanguage.Python);
    BlockScript.Compile("LandLock(1,2,3,4,5);",BlockLanguage.JavaScript);
    BlockScript.Compile("GearRelease(1)",BlockLanguage.FSharp);
    Check(Guidance.Approach(new(1,0,-2),new(0,0,1),1)==new WorldPoint(1,0,0));
    Check(Guidance.Approach(new(0,0,-2),new(0,0,1),1)==new WorldPoint(0,0,-1));
    try{Guidance.Approach(new(0,0,2),new(0,0,1),1);Check(false);}catch(InvalidOperationException){}
    try{new FlightBase(default,double.NaN).Validate();Check(false);}catch(ArgumentException){}
    Check(new FlightBase(default,0).Validate().Clearance==0);
    Console.WriteLine("Approach geometry, gear commands and home validation passed.");
    BlockScript.Compile("Corridor(1,10,20,30,15,45,2); EmergencyLand(1);");
    BlockScript.Compile("print(FuelPercent(1))\nprint(FuelLiters(1))",BlockLanguage.Python);
    BlockScript.Compile("Deliver(1,2,3,4,0,5,0,\"SteelPlate\",4);",BlockLanguage.JavaScript);
    BlockScript.Compile("let reserve = EnergyPercent(1)",BlockLanguage.FSharp);
    Check(Guidance.TerrainConsensus(15,14)==14 && Guidance.TerrainConsensus(14,15)==14);
    Check(Guidance.TerrainConsensus(null,15)==null && Guidance.TerrainConsensus(12,15)==null);
    Check(Guidance.TerrainConsensus(double.NaN,10)==null && Guidance.TerrainConsensus(-1,0)==null);
    Check(Guidance.LandingSites(axes355).Distinct().Count()==13);
    var deliveryPreview=new ConveyorPlan(4,true,[new RouteStep(new(1,0),0,"Connected"){MassLimitedAmount=4}]);
    Check(deliveryPreview.Allocated==4 && deliveryPreview.Moved==0);
    Check(new FlightEnergy(1,4).Percent==25 && new TankLevel(Guid.Empty,5,10).Percent==50);
    try{_=new FlightEnergy(0,0).Percent;Check(false);}catch(InvalidOperationException){}
    Console.WriteLine("Terrain agreement, emergency search, reserve levels and delivery commands passed.");
    BlockScript.Compile("CargoStop(1,2,3,4,0,5,0,\"SteelPlate\",2);Service(2,6,80,60);CargoStop(1,2,7,4,0,8,0,\"SteelPlate\",2);");
    BlockScript.Compile("ReserveHome(1,0,25,2); LandNear(1,10,20,30);");
    BlockScript.Compile("Refuel(2,3,4,80,60);");
    BlockScript.Compile("if Traffic(1):\n    Brake(1)",BlockLanguage.Python);
    var policy359=new ReservePolicy(0,30,2);
    Check(policy359.ShouldReturn(30) && policy359.ShouldReturn(0) && !policy359.ShouldReturn(30.01));
    try{policy359.ShouldReturn(double.NaN);Check(false);}catch(ArgumentException){}
    Check(FlightMath.Sweep(new(12,0,-12),new(16,0,-16),new(2,2,2)));
    Check(!FlightMath.Sweep(new(12,5,-12),new(16,0,-16),new(2,2,2)));
    Console.WriteLine("Cargo stops, dock service, low reserves and crossing traffic passed.");
    BlockScript.Compile("Priority(1,80); ReserveDock(2,3,20); ReleaseDock(2,3); Mine(4,10,5);");
    BlockScript.Compile("FreightClear(1); FreightAdd(1,2,3,2,0,3,0,\"SteelPlate\",5); FreightRun(1,4);");
    BlockScript.Compile("Echo(FreightNext(1)); Echo(DockOwner(3)); FreightResolve(1,1);");
    var ship10=new FreightAddress("Courier",new(1,2,3),Guid.NewGuid());
    var station10=ship10 with {Grid="Depot"};
    var pending10=new FreightPlan([new FreightStop(ship10,station10,ship10,0,station10,0,Guid.NewGuid(),5)],0,true);
    var saved10=System.Text.Json.JsonSerializer.Serialize(pending10.Validate());
    var loaded10=System.Text.Json.JsonSerializer.Deserialize<FreightPlan>(saved10)!.Validate();
    Check(loaded10.CheckTransfer && loaded10.Stops.Single()==pending10.Stops.Single());
    try{(loaded10 with {Next=1}).Validate();Check(false);}catch(ArgumentException){}
    using(var leaseWorld=new CancellationTokenSource())
    {
        var low10=DockQueue.Request(1,5,1,5,leaseWorld.Token,default);
        var high10=DockQueue.Request(2,5,90,5,leaseWorld.Token,default);
        Check(high10.GetAwaiter().GetResult().Port==2 && !low10.IsCompleted);
        DockQueue.Release(1,5);
        Check(DockQueue.Current(5)?.Port==2);
        DockQueue.Release(2,5);
        Check(low10.GetAwaiter().GetResult().Port==1);
        leaseWorld.Cancel();
        Check(DockQueue.Current(5)==null);
    }
    Console.WriteLine("Freight recovery, dock arbitration, lease cleanup and drill signature passed.");
    BlockScript.Compile("ScanOre(1,12);Excavate(1,2,\"*\",12,5,12);");
    BlockScript.Compile("PostJob(1,\"km\",3,3,0,\"Iron\",2,90);Dispatch(1,2,2,0,5);Unload(1,2,2,0,3,0);");
    BlockScript.Compile("DispatchResume();FreightResume();Echo(JobStatus(1,\"km\"));");
    var job11=new FleetJob("km",station10,station10,0,pending10.Stops[0].Item,5,90);
    Check(job11.Status=="Open");
    var mission11=pending10 with {CheckTransfer=false,Pilot=ship10,CruiseSpeed=5,Priority=90};
    var saved11=System.Text.Json.JsonSerializer.Serialize(job11 with {Terminal=ship10,Mission=mission11});
    var restored11=System.Text.Json.JsonSerializer.Deserialize<FleetJob>(saved11)!;
    Check(restored11.Status=="Assigned" && restored11.Terminal==ship10 &&
        restored11.Mission!.Validate() is {Priority:90,CruiseSpeed:5} && restored11.Mission.Pilot==ship10);
    Check((job11 with {Mission=pending10}).Status=="Review");
    Check((job11 with {Mission=mission11 with {Next=1}}).Status=="Delivered");
    var low11=job11 with {Name="local",Priority=5};
    var tie11=job11 with {Name="same-priority"};
    var backlog11=new[]{restored11,low11,job11,tie11};
    Check(FleetJob.Select(backlog11,"Courier",_=>5,_=>true)==job11);
    Check(FleetJob.Select(backlog11,"Courier",_=>5,j=>j.Priority<90)==low11);
    Check(FleetJob.Select(backlog11,"Depot",_=>5,_=>true)==null);
    Check(FleetJob.Select(backlog11,"Courier",_=>4,_=>true)==null);
    Check(FleetJob.Select([restored11],"Courier",_=>5,_=>true)==null);
    Console.WriteLine("Shared freight persistence, dispatch priority, status transitions and mining command signatures passed.");
    BlockScript.Compile("MineOrder(1,\"ore\",\"Iron\",40,50);Echo(OreDue(1,\"ore\"));MineFleet(1,2,12,5,12,3,4,5);");
    BlockScript.Compile("MineLoop(1,2,\"Iron\",12,5,12,2);FeedOre(2,4,5);JobPriority(1,\"km\",75);JobCancel(1,\"local\");");
    var order12=new MiningOrder("one",Guid.NewGuid(),10,50);
    BlockScript.Compile("ShuttleAssign(1,2,3,4,5,\"Iron\",2);ShuttleCare(6,7,50,8,9);ShuttleRun();");
    BlockScript.Compile("FleetDuty(12,30);QueueShift(12,5000,18,5,12,1);FleetStock(4,6,\"Iron\",100,20);DutyOff();");
    BlockScript.Compile("RepairSupply(4,5);ResumeShift();FleetShift(2,5000,18,5,12,2);");
    BlockScript.Compile("MineShift(2,5000,18,5,12,3);");
    var lane15 = new TransitLane(new(-10,0,0), new(10,0,0), 1);
    foreach (var crossing15 in new TransitLane[] {
        new(new(0,-10,0), new(0,10,0), 1), new(new(8,2,0), new(12,2,0), 1),
        new(new(12,0,0), new(12,0,0), 1), new(new(15,0,0), new(-15,0,0), 0) })
        Check(lane15.Conflicts(crossing15) && crossing15.Conflicts(lane15));
    Check(!lane15.Conflicts(new(new(0,-10,3),new(0,10,3),1)));
    Check(!lane15.Conflicts(new(new(13,0,0),new(30,0,0),1)));
    BlockScript.Compile("Prospect(2,5000);TravelSite(2,5000);ShuttleRoute(2,18,5,12,2);AutoRepair(3,8);ShuttleCycle();");
    BlockScript.Compile("ShuttleMine(2,16,5,12);ShuttleRun();ShuttleReturn();");
    BlockScript.Compile("Echo(ShuttleStatus(1));ShuttleResolve(1,1);ShuttleReturn();ShuttleReset(1);");
    var shuttle13=new MiningShuttle(ship10,ship10,ship10,ship10,station10,station10,order12.Item,2);
    Check(shuttle13.Status=="Ready" && (shuttle13 with {Trip=pending10}).Status=="Review");
    var arriving13=shuttle13 with {Trip=mission11 with {Next=1}};
    Check(arriving13.Status=="Service" && (arriving13 with {Serviced=true}).Status=="Complete");
    Check((arriving13 with {Serviced=true,Returning=true}).Status=="Returning");
    var urgent12=order12 with {Name="two",Priority=90};
    Check(MiningOrder.Choose([order12,urgent12],[order12.Item],_=>0)==urgent12);
    Check(MiningOrder.Choose([order12,urgent12],[order12.Item],j=>j=="two"?10:0)==order12);
    Check(MiningOrder.Choose([order12,urgent12],[],_=>0)==null);
    Check((urgent12 with {MinedKg=11}).RemainingKg==0);
    Console.WriteLine("Mining order selection, reserved demand, overshoot and script signatures passed.");
    Console.WriteLine("Block script languages, diagnostics, bounds and cancellation passed.");
    CellBounds body=new(new(-5,-5,-5),new(4,4,4));
    Check(ModContext.Touches(body,new(new(5,0,0),new(6,7,8))));
    Check(ModContext.Touches(body,new(new(-6,-3,-3),new(-6,3,3))));
    Check(!ModContext.Touches(body,body));
    Check(!ModContext.Touches(body,new(new(5,5,0),new(6,7,8))));
    Check(!ModContext.Touches(body,new(new(6,0,0),new(7,1,1))));
    ItemPull pullTest=new(new(12,0),ore,10,TimeSpan.FromSeconds(1));
    ModContext.ValidatePull(pullTest);
    foreach(var bad in new[]{pullTest with {Amount=0},pullTest with {Timeout=TimeSpan.FromHours(1)},
        pullTest with {Destination=new(10,-1)},pullTest with {Item=Guid.Empty}})
    {
        bool invalidPull=false;
        try{ ModContext.ValidatePull(bad); }catch(ArgumentOutOfRangeException){ invalidPull=true; }
        Check(invalidPull);
    }
    SavedUpgrade physical=new(Addr(0),Addr(2),new(UpgradeSlot.Speed,1.5m),1,1);
    Check(System.Text.Json.JsonSerializer.Deserialize<SavedUpgrade>(System.Text.Json.JsonSerializer.Serialize(physical))==physical);
    Console.WriteLine("Mount contact, saved profiles and item pull bounds passed.");
    Console.WriteLine("Upgrade factor limits and resource sample comparisons passed.");
    Console.WriteLine("Dock transitions, missing supplier isolation, saved pause and remapped machine IDs passed.");
    var restoredPlan=System.Text.Json.JsonSerializer.Deserialize<SavedSchedule>(System.Text.Json.JsonSerializer.Serialize(savedPlan))!;
    Check(restoredPlan.Paused && restoredPlan.Resolve(sites.Select(b=>b with {Id=b.Id+100}).ToArray())?.Supplier?.Dock==new ConnectorPair(104,103,2,1));
    Check(restoredPlan.Resolve([..sites,sites[1] with {Id=22}])==null && restoredPlan.Resolve(sites[..4])==null);
    bool invalid=false;
    try { (testPlan with {ReserveMW=float.NaN}).Ranked(); }
    catch(ArgumentException) { invalid=true; }
    Check(invalid);
    var smelt=new RecipeDefinitionInfo(Guid.NewGuid(),"s","s",TimeSpan.Zero,[new(ore,3)],[new(bar,2)]);
    var build=new RecipeDefinitionInfo(Guid.NewGuid(),"b","b",TimeSpan.Zero,[new(bar,3)],[new(part,1)]);
    var recipes=new RecipeCatalog([], [smelt,build],[],[]);
    var choices=new Dictionary<Guid,Guid>{{bar,smelt.Id},{part,build.Id}};
    var plan=ModContext.ExpandIngredients(recipes,part,2,new Dictionary<Guid,decimal>{{bar,2},{ore,4}},choices);
    Check(plan.Runs.SequenceEqual([new IngredientRun(smelt.Id,2),new IngredientRun(build.Id,2)]));
    Check(plan.Missing.Single()==new RecipeIngredient(ore,2) && !plan.CanCraft);
    var loop=new RecipeCatalog([], [smelt with { Inputs=[new(part,1)] },build],[],[]);
    bool refused=false;
    try { ModContext.ExpandIngredients(loop,part,1,new Dictionary<Guid,decimal>(),choices); }
    catch(InvalidOperationException) { refused=true; }
    Check(refused);
    using var claimWorld=new CancellationTokenSource();
    var owner=new ModContext("reservation",_=>{});
    InventoryReservation Claim(decimal n)=>new(owner,new(501,0),ore,n,TimeSpan.FromSeconds(20),claimWorld.Token);
    using var firstClaim=Claim(6);
    using var nextClaim=Claim(5);
    Check(firstClaim.Acquire(10) && !nextClaim.Acquire(10));
    var request=new RouteRequest(new(501,0),[new(502,0)],ore,6,false,1);
    Check(!InventoryReservation.Allows(request,10) && InventoryReservation.Allows(request with {Claim=firstClaim},10));
    firstClaim.Spend(2);
    Check(firstClaim.Remaining==4);
    firstClaim.Dispose();
    Check(nextClaim.Acquire(8));
    claimWorld.Cancel();
    Check(nextClaim.Remaining==0 && InventoryReservation.Allows(request,8));
    Console.WriteLine("Recipe expansion, cycle rejection, reservations and balanced batch shares passed");
    var plate=Guid.NewGuid();
    var other=Guid.NewGuid();
    var queue=new QueueSnapshot(1,new(plate,3),[new(plate,2),new(other,8),new(plate,1)]);
    Check(queue.CountBatches(plate)==6 && queue.CountBatches(other)==8 && queue.CountBatches(Guid.NewGuid())==0);
    InventoryKey a=new(1,0), b=new(2,0), c=new(3,0);
    using var stop=new CancellationTokenSource();
    var scan=new GridStock(new ModContext("test",_=>{}),1,stop.Token,[
        new(a,1,"test","A",[new(plate,"plate",3),new(plate,"plate",2)],[a,b,b,c]),
        new(b,1,"test","B",[new(plate,"plate",1)],[a]),
        new(c,1,"test","C",[],[])]);
    Check(scan.Totals[plate]==6 && scan.Bins[a].Items[plate]==5);
    Check(scan.Bins[a].Peers.SequenceEqual([b]) && scan.Bins[c].Peers.IsEmpty);
    stop.Cancel();
    Check(scan.TransferAsync(a,b,plate,1,false).IsCanceled);
    var resource=new GridResource("Electricity",new(10,7,12),[2]);
    Check(resource.Headroom==3 && resource.Shortfall==5);
    Console.WriteLine("Grid stock, links, cancellation, queues and supply passed");
    var guard = new ModManager.DetachGuard();
    Check(!guard.Hold(false, 0));
    Check(guard.Hold(true, 100));
    Check(guard.Hold(false, 60000)); // breakpoint outlasted the old timeout
    Check(guard.Hold(false, 62999));
    Check(guard.Hold(true, 63000));
    Check(guard.Hold(false, 64000));
    Check(!guard.Hold(false, 67000));
    Console.WriteLine("Long pause, detach and reattach guard passed");
    var group = new TerminalBlockGroup(1, Guid.NewGuid(), "Cargo", [1, 2]);
    Check(GroupBridge.Valid(group));
    Check(!GroupBridge.Valid(group with { Blocks = [1, 1] }));
    Check(!GroupBridge.Valid(group with { Blocks = [] }));
    Check(!GroupBridge.Valid(group with { Blocks = [0] }));
    Check(!GroupBridge.Valid(group with { Blocks = [.. Enumerable.Range(1,257).Select(i=>(long)i)] }));
    Check(!GroupBridge.Valid(group with { Name = "line\nbreak" }));
    Check(!GroupBridge.Valid(group with { Name = new string('x',65) }));
    Check(!GroupBridge.Valid(group with { HasChildren = true }));
    Check(!GroupBridge.Valid(group with { Parent = Guid.NewGuid() }));
    Check(ScriptingApi.Version.ToString()==typeof(IMod).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute),false)
        .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion.Split('-','+')[0]);
    Console.WriteLine("Terminal group guards and runtime version passed");
}

var contract = typeof(IMod).Assembly;
var runtime = typeof(ModManager).Assembly;
Check(contract.GetName().Name == "SE2ML" && runtime.GetName().Name == "SE2ML.Loader");
Check(contract.GetReferencedAssemblies().All(a => a.Name!.StartsWith("System.", StringComparison.Ordinal)));
Check(runtime.GetReferencedAssemblies().Any(a => a.Name == "SE2ML"));
Check(typeof(HelloWorld).Assembly.GetReferencedAssemblies().All(a =>
    a.Name == "SE2ML" || a.Name!.StartsWith("System.", StringComparison.Ordinal)));
Check(runtime.GetExportedTypes().Length == 0);
Console.WriteLine("Scripting API and loader dependency checks passed");

{
    var moving329=new MovingObstacle(new WorldObstacle(4,5,new(new(0,2,0),new(.25,.25,.25))),new(0,-2,0),0);
    var prediction329=moving329.Forecast(1);
    Check(prediction329.Center==new WorldPoint(0,1,0) && prediction329.Half==new WorldPoint(.25,1.25,.25));
    Check((moving329 with{RotationMetresPerSecond=2}).Forecast(.5).Half.Z==1.25);
    var start329=new WorldPoint(-2,0,0);
    var goal329=new WorldPoint(2,0,0);
    var workspace329=new MotionBox(default,new(3,3,3));
    Check(DynamicAvoidance.Replan(start329,goal329,default,workspace329,[moving329],.25).Length==1);
    var route329=DynamicAvoidance.Replan(start329,goal329,default,workspace329,[moving329],1);
    Check(route329.Length>1 && route329[^1]==goal329);
    foreach(var dest in route329){
        Check(new MotionBox(start329,default).Contact(dest,prediction329,prediction329.Center)==null);
        start329=dest;
    }
    try{moving329.Forecast(double.NaN);throw new Exception("Nonfinite horizon accepted");}catch(ArgumentOutOfRangeException){}
    Console.WriteLine("Velocity forecast, rotation padding and predictive detour passed");
    var rod328=new RotatingBox(new(2,0,0),new(.5,.1,.1));
    var q0=System.Numerics.Quaternion.Identity;
    var q90=System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitZ,MathF.PI/2);
    var mid328=new MotionBox(new(1.4,1.4,0),new(.05,.05,.05));
    Check(rod328.Sweeps(default,q0,default,q90,mid328));
    Check(!rod328.Sweeps(default,q0,default,q90,mid328 with{Center=new(1.4,1.4,3)}));
    var wall328=new MotionBox(default,new(.1,4,1));
    var start328=new WorldPoint(-2,0,0);
    var goal328=new WorldPoint(2,0,0);
    var size328=new WorldPoint(.1,.1,.1);
    var path328=SpatialPlanner.Plan(start328,goal328,size328,new(default,new(3,3,3)),[wall328]);
    Check(path328[^1]==goal328 && path328.Any(p=>Math.Abs(p.Z)>1.1));
    foreach(var p in path328){
        Check(new MotionBox(start328,size328).Contact(p,wall328,default)==null);
        start328=p;
    }
    var lib328=new NodeLibrary();
    lib328.Register("test.pick",(node,ct)=>Task.FromResult(node.Argument=="6,3"));
    var graph328=new ControlGraph(1,[new ControlNode(1,"test.pick",0,0){Argument="6,3"}]);
    Check(await graph328.RunNodesAsync(lib328));
    try{await graph328.RunNodesAsync(new NodeLibrary());throw new Exception("Unknown node accepted");}
    catch(ArgumentException){}
    Console.WriteLine("Rotating mid-arc contact, 3D overflight and custom graph binding passed");
    var tool=new MotionBox(new(-1,0,0),new(.1,.1,.1));
    var barrier=new MotionBox(default,new(.1,.2,.1));
    Check(Math.Abs(tool.Contact(new(1,0,0),barrier,default)!.Value-.4)<1e-9);
    Check(tool.Contact(new(1,0,0),barrier,new(-2,0,0))==.2);
    Check(tool.Contact(new(-1,2,0),barrier,default)==null);
    var sweep=new SweepGuard();
    Check(sweep.Check(tool,barrier));
    Check(!sweep.Check(tool with {Center=new(1,0,0)},barrier));
    sweep.Reset();
    Check(!sweep.CheckAhead(tool,barrier,new(1,0,0),default));
    var space=new MotionBox(default,new(2,2,.5));
    var route327=MotionPlanner.Plan(tool.Center,new(1,0,0),tool.Half,space,[barrier]);
    Check(route327.Length>1 && route327[^1]==new WorldPoint(1,0,0));
    foreach(var end in route327){
        Check(tool.Contact(end,barrier,default)==null);
        tool=tool with{Center=end};
    }
    bool noPath=false;
    try{MotionPlanner.Plan(new(-1,0,0),new(1,0,0),default,space,[barrier with {Half=new(.2,3,1)}]);}
    catch(InvalidOperationException){noPath=true;}
    Check(noPath);
    var graph327=new ControlGraph(1,[new(1,"sense",0,0,2,3),new(2,"wrong",0,0),new(3,"right",0,0)]);
    Check(await graph327.RunAsync(new Dictionary<string,Func<CancellationToken,Task<bool>>>{
        ["sense"]=_=>Task.FromResult(false),["wrong"]=_=>throw new Exception("Bad branch"),["right"]=_=>Task.FromResult(true)}));
    try{new ControlGraph(1,[new(1,"loop",0,0,1)]).Validate(["loop"]);throw new Exception("Cycle accepted");}
    catch(ArgumentException){}
    Console.WriteLine("Sweep tunnelling, braking, motion planning, blocked route and graph checks passed");
    var rod=new StructuralLife(new(20,250,100,1000,10000,20));
    double area=Math.PI*100;
    var initial=rod.Advance(default,-50*area,50*area,250,2000,10);
    Check(Math.Abs(initial.Life.Fatigue-.25)<1e-8 && Math.Abs(initial.Life.Wear-.1)<1e-8);
    Check(rod.Evaluate(default,-251*area).Fault==MachineFault.Yield);
    Check(rod.Advance(initial.Life,0,100*area,751,0,0).Fault==MachineFault.Fatigue);
    Check(rod.Advance(initial.Life,0,0,0,9000,20).Fault==MachineFault.Wear);
    Check(rod.Advance(default,10,10,10000,0,0).Life==default);
    try{rod.Advance(default,10,0,1,0,0);throw new Exception("Inverted force range accepted");}
    catch(ArgumentOutOfRangeException){}
    try{rod.Evaluate(new(double.NaN,0,0),0);throw new Exception("Corrupt life accepted");}
    catch(ArgumentOutOfRangeException){}
    Console.WriteLine("Rod stress, signed load range, fatigue accumulation and pressure wear checks passed");
    foreach(bool reverse in new[]{false,true}){
        var pose=Kinematics.SolveArm(2,1,1.5,.75,reverse);
        double tip=pose.Shoulder+pose.Elbow;
        Check(Math.Abs(2*Math.Cos(pose.Shoulder)+Math.Cos(tip)-1.5)<1e-9);
        Check(Math.Abs(2*Math.Sin(pose.Shoulder)+Math.Sin(tip)-.75)<1e-9);
        Check((pose.Elbow<0)==reverse);
    }
    Check(Kinematics.SolveLift(1,4,0,2,-1)==new LiftPose(2,-Math.PI/2));
    try{Kinematics.SolveArm(1,1,3,0);throw new Exception("Unreachable arm accepted");}
    catch(ArgumentOutOfRangeException){}
    try{Kinematics.SolveLift(1,4,1,5,0);throw new Exception("Overtravel accepted");}
    catch(ArgumentOutOfRangeException){}
    double loadSample=9;
    var sensor=MachineSensor.Threshold("load",()=>loadSample,8,10);
    Check(!sensor.Read());
    loadSample=10;Check(sensor.Read());
    loadSample=9;Check(sensor.Read());
    loadSample=8;Check(!sensor.Read());
    Check(sensor.Or(sensor.Not()).Read() && !sensor.And(sensor.Not()).Read());
    loadSample=double.NaN;
    try{sensor.Read();throw new Exception("Bad sensor accepted");}catch(InvalidOperationException){}
    Console.WriteLine("Two-link inverse kinematics, lift workspace, logic and sensor hysteresis passed");
    var slide=new PistonReading(1,0,0,4);
    Check(MachineAxis.LinearError(slide,4)==3 && MachineAxis.LinearError(slide,0)==-1);
    Check(double.IsNaN(MachineAxis.LinearError(slide,4.01)));
    Check(double.IsNaN(MachineAxis.LinearError(slide with {Position=float.NaN},1)));
    var program=new MachineProgram().WaitFor("gate",()=>true,TimeSpan.FromSeconds(1));
    try{program.WaitFor("gate",()=>false,TimeSpan.FromSeconds(1));throw new Exception("Duplicate step accepted");}
    catch(ArgumentException){}
    try{program.Move("empty");throw new Exception("Empty move accepted");}
    catch(ArgumentException){}
    try{program.WaitFor("zero",()=>true,TimeSpan.Zero);throw new Exception("Empty timeout accepted");}
    catch(ArgumentOutOfRangeException){}
    Console.WriteLine("Machine program step validation, encoder and linear limit checks passed");
    var rotary=new HingeReading(3,0,-3,3,false,1,0,false);
    Check(Math.Abs(ProtectedMachine.AngularError(rotary,-3)-(Math.Tau-6))<1e-9);
    Check(ProtectedMachine.AngularError(rotary with {Limited=true},-3)==-6);
    Check(double.IsNaN(ProtectedMachine.AngularError(rotary with {Limited=true},3.01)));
    Check(double.IsNaN(ProtectedMachine.AngularError(rotary with {Angle=float.NaN},0)));
    Console.WriteLine("Angular wrap, hard stops and invalid encoder checks passed");
    var pump=new HydraulicPump(20,1200,250);
    var network=new HydraulicNetwork(pump);
    var tank=new HydraulicReservoir(100,100);
    var branch=new HydraulicBranch(new(100,40,20,1200),4,66000);
    var single=network.Plan(tank,branch);
    var pair=network.Plan(tank,branch,branch);
    Check(Math.Abs(pair.Seconds-2*single.Seconds)<1e-8);
    Check(Math.Abs(pair.Outputs.Sum(o=>o.FlowLpm)-1200)<1e-6);
    Check(Math.Abs(pair.TankAfter.Litres-89.9469035)<.00001);
    var back=branch with {TravelMetres=-4};
    var home=network.Plan(pair.TankAfter,back,back);
    Check(home.Outputs.All(o=>o.Velocity<0) && Math.Abs(home.TankAfter.Litres-100)<1e-8);
    var twoPumps=new HydraulicNetwork(pump,pump).Plan(tank,branch,branch);
    Check(Math.Abs(twoPumps.Seconds-single.Seconds)<1e-8);
    var limited=new HydraulicNetwork(new HydraulicPump(20,1200,25)).Plan(tank,branch,branch);
    Check(Math.Abs(limited.PressureMPa*limited.Outputs.Sum(o=>o.FlowLpm)/60-25)<1e-8);
    var mixed=network.Plan(new(100,50),branch,back with {TravelMetres=-2});
    Check(Math.Abs(mixed.Outputs[0].Velocity+2*mixed.Outputs[1].Velocity)<1e-8);
    void Reject(HydraulicReservoir reservoir,HydraulicBranch leg){
        try{network.Plan(reservoir,leg);}
        catch(InvalidOperationException){return;}
        throw new Exception("Unsafe circuit accepted");
    }
    Reject(new(1,1),branch);
    Reject(tank,back);
    Reject(tank,branch with {LoadNewtons=200000});
    Console.WriteLine("Hydraulic flow sharing, pump power, pressure, volume and return checks passed");
}

var history = new List<string>();
var session = new Lifecycle((world,loaded) => history.Add($"{world.Id}/{loaded}"));
if (args.Length != 0)
{
    foreach (var line in File.ReadLines(args[0])) session.Accept(line);
    Console.WriteLine(string.Join(",",history));
    if (string.Join(",",history) != "1/True,1/False") throw new Exception("Unexpected replay");
    return;
}
void Send(string message) => session.Accept("timestamp - Main Thread ->  " + message);
void Check(bool ok) { if (!ok) throw new Exception("Lifecycle assertion failed"); }
Send("LOADING_TIME|Session|123");
Send("LOADING_BEGIN|Session");
Send("GameAppComponent.Disconnect() - END");
Send("LOADING_TIME|Session|321");
Check(history.Count == 0);
Send("LOADING_BEGIN|Session");
Send("GameCoreScene UnloadAllScenes GameClient");
Send("LOADING_TIME|Session|100");
Send("LOADING_TIME|Session|100");
Check(session.Current?.Id == 1);
Send("GameCoreScene UnloadAllScenes GameClient");
Send("GameAppComponent.TransitionToMainMenu() - WaitForPinning");
Send("LOADING_BEGIN|Session");
Send("LOADING_TIME|Session|100");
Send("LOADING_BEGIN|ApplicationExit");
session.End();
Check(string.Join(",",history) == "1/True,1/False,2/True,2/False");
Console.WriteLine("Lifecycle tests passed");
var grid = new object();
var definition = Guid.NewGuid();
CubeBlockComponent[] fixture = [new(grid,definition,true),new FunctionalBlockComponent(grid,definition),
    new(grid,definition,false)];
var api = ModHost.Create("tests",Console.WriteLine);
Bridge.Reset(1);
var captured = await api.CaptureBlocksAsync(new(1));
GC.KeepAlive(fixture);
Check(captured.Length == 2 && captured.All(b => b.DefinitionId == definition));
Check(captured[0].GridId == captured[1].GridId && captured[0].Id != captured[1].Id);
Check(api.GetBlock(captured[0].Id) == captured[0]);
Bridge.Reset(0);
Check(api.GetBlock(captured[0].Id) == null && api.GetBlocks().Length == 0);
Check((await api.CaptureBlocksAsync(new(1))).Length == 0);
Console.WriteLine("Snapshot tests passed");

var sample = new HelloWorld();
var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var output = new List<string>();
var context = ModHost.Create("HelloWorld", line => {
    lock (output) output.Add(line);
    if (line.Contains("Lookup ")) completed.TrySetResult();
    if (line.Contains("failed")) completed.TrySetException(new Exception(line));
});
sample.OnLoad(context);
var integrated = new Lifecycle((world,loaded) => {
    Bridge.Reset(loaded ? world.Id : 0);
    context.Transition(world,loaded);
});
var replay = Environment.GetEnvironmentVariable("SE2ML_TEST_LOG");
IEnumerable<string> input = replay == null
    ? ["test ->  LOADING_BEGIN|Session", "test ->  LOADING_TIME|Session|42", "test ->  LOADING_BEGIN|ApplicationExit"]
    : File.ReadLines(replay);
foreach (var line in input)
{
    integrated.Accept(line);
    if (integrated.Current != null) await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
}
GC.KeepAlive(fixture);
Check(integrated.Current == null && completed.Task.IsCompletedSuccessfully);
lock (output) File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"fixture.log"),output);

var native = Bridge.SetSession([new(0, 1, definition, "FunctionalBlockComponent"),
    new(0, 1, definition, "CubeBlockComponent")])!;
Check(Bridge.SetSession([]) == null);
var snapshot = await api.CaptureBlocksAsync(native);
Check(snapshot.Length == 2 && snapshot[0].Id != snapshot[1].Id);
var saved = snapshot[0];
snapshot[0] = snapshot[1];
Check(api.GetBlock(saved.Id) == saved);
Check(Bridge.SetSession(null) == native && Bridge.SetSession(null) == null);
Check(api.GetBlocks().Length == 0 && api.GetBlock(saved.Id) == null);
var second = Bridge.SetSession([saved])!;
Check(second.Id != native.Id && api.GetBlocks().Single().Id != saved.Id);
Check((await api.CaptureBlocksAsync(native)).Length == 0);
Check(Bridge.SetSession(null) == second);
Console.WriteLine("Native snapshot lifecycle tests passed");

var properties = new BlockProperties("Test cube",new(1,2,3),new(2,3,4),1f,0.8f,800f);
var observed = new List<string>();
var ctx = ModHost.Create("events", _ => {});
ctx.BlockAdded += _ => throw new Exception("Expected subscriber failure");
ctx.BlockAdded += b => observed.Add($"add:{b.Id}:{ctx.GetBlock(b.Id) == b}");
ctx.BlockRemoved += b => observed.Add($"remove:{b.Id}:{ctx.GetBlock(b.Id) == null}");
Check(Bridge.AddBlock(saved) == null);
long baseline = 0;
Bridge.SetSession([saved],(_,id) => baseline = id);
Check(ctx.GetBlock(baseline) != null && observed.Count == 0);
var added = Bridge.AddBlock(saved with { Properties = properties })!;
ctx.NotifyBlock(added,true);
Check(ctx.GetBlocks().Length == 2 && ctx.GetBlock(added.Id)?.Properties == properties);
var removed = Bridge.RemoveBlock(added.Id)!;
ctx.NotifyBlock(removed,false);
Check(added == removed && Bridge.RemoveBlock(removed.Id) == null);
Check(observed.SequenceEqual([$"add:{added.Id}:True",$"remove:{added.Id}:True"]));
Check(Bridge.RemoveBlock(baseline) != null);
Bridge.SetSession(null);
Check(ctx.GetBlocks().Length == 0);
Console.WriteLine("Block event and property tests passed");

var eventsLog = new List<string> { "Native block listeners ready" };
var eventContext = ModHost.Create("HelloWorld", eventsLog.Add);
sample.OnLoad(eventContext);
Bridge.SetSession([]);
var live = Bridge.AddBlock(added)!;
eventContext.NotifyBlock(live,true);
eventContext.NotifyBlock(Bridge.RemoveBlock(live.Id)!,false);
Bridge.SetSession(null);
File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"events.log"),eventsLog);

bool enabled = true, failRead = false;
PowerAccess.Dispatch = (id, action) => Task.FromResult(action(
    () => failRead && !enabled ? throw new IOException("Test read failure") : new PowerState(enabled,enabled,true),
    value => enabled = value));
var result = await api.TestPowerCycleAsync(1);
Check(result.Before.Enabled && !result.Off.Enabled && result.Restored.Enabled && enabled);
Check(!(await api.SetEnabledAsync(1,false)).Enabled);
try { await api.TestPowerCycleAsync(1); throw new Exception("Disabled target was accepted"); }
catch (InvalidOperationException) { Check(!enabled); }
Check((await api.SetEnabledAsync(1,true)).Enabled);
failRead = true;
try { await api.TestPowerCycleAsync(1); throw new Exception("Missing read failure"); }
catch (IOException) { Check(enabled); }
PowerAccess.Dispatch = null;
try { await api.ReadPowerAsync(1); throw new Exception("No session"); }
catch (InvalidOperationException) {}
Console.WriteLine("Power read, write and restoration tests passed");

var sampleProduction = new ProductionState(1,1,3200,0,false,0);
ProductionAccess.Handler = (id,speed,yield,trial,demand) => {
    Check(id == 4787);
    var updated = sampleProduction with { Speed = speed ?? 1, Yield = yield ?? 1, RequestedPower = demand ?? 0 };
    return Task.FromResult(new ProductionTrial(sampleProduction,updated,sampleProduction));
};
Check(await api.ReadProductionAsync(4787) == sampleProduction);
var productionResult = await api.SetProductionAsync(4787,1.25f,1.1m);
Check(productionResult.Speed == 1.25f && productionResult.Yield == 1.1m);
Check((await api.SetPowerRequestAsync(4787,10)).RequestedPower == 10);
foreach (var invalid in new[]{float.NaN,float.PositiveInfinity,0,-1})
{
    try { await api.SetProductionAsync(4787,invalid,1); throw new Exception("Invalid speed"); }
    catch (ArgumentOutOfRangeException) {}
}
try { await api.SetProductionAsync(4787,1,0); throw new Exception("Invalid yield"); }
catch (ArgumentOutOfRangeException) {}
try { await api.SetPowerRequestAsync(4787,-1); throw new Exception("Invalid demand"); }
catch (ArgumentOutOfRangeException) {}
ProductionAccess.Handler = null;
try { await api.ReadProductionAsync(4787); throw new Exception("Missing session"); }
catch (InvalidOperationException) {}
Console.WriteLine("Production API dispatch and validation tests passed");

var inputId = Guid.NewGuid();
var product = Guid.NewGuid();
var signature = new RecipeSignature(Guid.NewGuid(), [inputId], [product]);
InventoryChange[] conversion = [new(new(1,0), inputId,"Ore",-10),new(new(1,1),product,"Magnet",1)];
Check(RecipeSignature.Match(conversion,0,1,[signature]) == signature.Id);
Check(RecipeSignature.Match(conversion[1..],0,1,[signature]) == null);
Check(RecipeSignature.Match(conversion,0,1,[signature, signature with { Id = Guid.NewGuid() }]) == null);
Check(RecipeSignature.Match(conversion,1,0,[signature]) == null);
var testMod = ModHost.Create("SettingsFixture-" + Guid.NewGuid().ToString("N"), Console.WriteLine);
var settingsBlock = saved with { GridName = "Demo", Properties = properties with { Name = "Refinery" } };
var settingsWorld = Bridge.SetSession([settingsBlock])! with { StorageId = Guid.NewGuid().ToString("N") };
testMod.Transition(settingsWorld, true);
var selected = testMod.Blocks("refinery","demo").Single();
Check(testMod.Block(selected.Id)?.Name == "Refinery");
{
    var target=new StockTarget(Guid.NewGuid(),Guid.NewGuid(),20,4);
    var address=ProductionAddress.Capture(selected.Info);
    Check(address.Resolve([selected.Info with {Id=9123}])==9123);
    Check(address.Resolve([selected.Info,selected.Info with {Id=9123}])==null);
    Check(address.Resolve([selected.Info with {GridName="different"}])==null);
    var profile=new ProductionProfile([address],address,0,address,1,target,true);
    testMod.Settings.Write("production:test",profile);
    var savedFleet=testMod.LoadProductionProfile("test");
    Check(savedFleet?.Machines.Single()==address && savedFleet.Target==target && savedFleet.RequirePhysicalPath);
    Check(testMod.RemoveProductionProfile("test") && testMod.LoadProductionProfile("test")==null);
    selected.SaveStockTarget("plates",target);
    Check(selected.LoadStockTarget("plates")==target);
    var notices=new List<LogisticsChange>();
    testMod.LogisticsChanged+=notices.Add;
    var old=new GridStock(testMod,51,testMod.WorldStopping,[],testMod.Revision(51));
    var other=new GridStock(testMod,53,testMod.WorldStopping,[],testMod.Revision(53));
    Check(old.IsCurrentGrid);
    testMod.Publish(new GridSplit(51,52));
    Check(!old.IsCurrentGrid && other.IsCurrentGrid && notices.Single().IsSplit);
    var child=new GridStock(testMod,52,testMod.WorldStopping,[],testMod.Revision(52));
    var main=new GridStock(testMod,51,testMod.WorldStopping,[],testMod.Revision(51));
    var detector=new GridMergeDetector();
    var identity=new object();
    var piece=new GridMergeDetector.Piece(100,52,Guid.NewGuid(),identity,null,default,default);
    detector.Record(piece,1,false,1000);
    detector.Record(piece with { Block=101,Grid=51 },2,true,1010);
    var merged=detector.Sample(1200,id=>id==51?3:0).Single();
    testMod.Publish(merged);
    Check(!child.IsCurrentGrid && !main.IsCurrentGrid && other.IsCurrentGrid &&
        notices.Count==2 && notices.Last().MergeEvidence==GridMergeEvidence.EntityIdentity);
    testMod.LogisticsChanged-=notices.Add;
    Console.WriteLine("Stock settings, graph search and split/merge invalidation passed");
}
var retained = selected.Settings;
retained.Write("limit", 41);
var service=new MaintenanceLog(selected);
var usedRod=new RodLife(.2,.6,400);
service.Record(ServiceAction.Stroke,usedRod);
var spill=new HydraulicLeak(10).Litres(20,TimeSpan.FromSeconds(1));
Check(spill==1.24m && new HydraulicLeak(10).Litres(0,TimeSpan.FromSeconds(1))==0);
service.Record(ServiceAction.Leak,litres:spill);
try{service.Record(ServiceAction.Stroke,new RodLife());throw new Exception("Wear rollback accepted");}
catch(ArgumentException){}
try{new HydraulicLeak(-1).Litres(20,TimeSpan.FromSeconds(1));throw new Exception("Negative leak accepted");}
catch(ArgumentOutOfRangeException){}
try { BlockScript.Compile("RouteResume();");Check(false); } catch(BlockScriptError) {}
using(testMod.RegisterScriptLibrary(FleetOps.Entry.Commands,_=>true))
    BlockScript.Compile("MineBuffered(1,2,16,5,12,4,3,3,4);FeedBuffer(4,3,\"Iron\",3);");
var fleet36=new FleetOps.State(testMod);
var home13=new FreightAddress("Miner A",new(1,2,3),Guid.NewGuid());
var plant13=home13 with {Grid="Ore depot"};
var assignment13=new MiningShuttle(home13,home13,home13,home13,plant13,plant13,Guid.NewGuid(),2,
    new ShuttleCare(home13,plant13,30,home13,home13),Origin:new(4,5,6));
var lead17 = assignment13 with { Duty = new(home13,10), Mission = new(home13,5000,18,10,20,3,90,new(50,20,10)) };
var spare17 = home13 with { Grid="Spare 17" };
var standby17 = assignment13 with { Terminal=spare17, Duty=new(spare17,15), Stock=new(plant13,spare17,assignment13.Ore,14,2) };
fleet36.SaveShuttle(lead17);
fleet36.SaveShuttle(standby17);
fleet36.Handoff(lead17,standby17);
Check(fleet36.MiningShuttles.Single(a=>a.Terminal==home13).Mission==null);
Check(fleet36.MiningShuttles.Single(a=>a.Terminal==spare17).Mission==(lead17.Mission with { Drill=spare17 }));
try { fleet36.Handoff(lead17,standby17); throw new Exception("Replayed a handoff"); } catch(InvalidOperationException) {}
testMod.Settings.Delete("MiningShuttles.v1");
fleet36.SaveShuttle(assignment13);
try{fleet36.SaveShuttle(assignment13 with {Terminal=home13 with {Cell=new(2,3,4)}});throw new Exception("Duplicate shuttle");}
catch(InvalidOperationException){}
var first16=assignment13 with { Mission=new(home13,5000,18,5,12,2,70), Supply=new(home13,plant13) };
var second16=first16 with { Terminal=home13 with {Grid="Miner B"} };
fleet36.SaveShuttle(first16);
fleet36.SaveShuttle(second16);
WorldPoint site16=new(100,200,300), alternate16=new(300,200,300);
var claims16=await Task.WhenAll(new[]{first16,second16}.Select(a=>Task.Run(()=>fleet36.ClaimSite(a,[site16,alternate16]))));
Check(claims16.Contains(site16) && claims16.Contains(alternate16));
fleet36.RecordSite(first16.Ore,site16,DepositState.Available,true);
fleet36.RecordSite(first16.Ore,site16,DepositState.Depleted);
var ore12=Guid.NewGuid();
fleet36.SetMiningOrder("fleet",ore12,8,50);
var miners12=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Task.Run(()=>fleet36.ClaimOre([ore12],5))));
Check(miners12.Count(m=>m.HasValue)==2 && miners12.Sum(m=>m?.kg??0)==8);
fleet36.SetMiningOrder("fleet",ore12,12,95);
var extra12=fleet36.ClaimOre([ore12],5)!.Value;
Check(extra12.kg==4 && extra12.job.Priority==95);
fleet36.FinishOre(extra12.job,extra12.kg,0);
foreach(var claimed12 in miners12.OfType<(MiningOrder job,decimal kg)>())
    fleet36.FinishOre(claimed12.job,claimed12.kg,claimed12.kg);
Check(fleet36.MiningOrders.Single().RemainingKg==4);
testMod.Settings.Write("limit", 12);
Check(retained.Read("limit", -1) == 41 && testMod.Settings.Read("limit", -1) == 12);
var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var calls = 0;
using var schedule = testMod.Every(TimeSpan.FromMilliseconds(5), async token =>
{
    Interlocked.Increment(ref calls);
    fired.TrySetResult();
    try { await Task.Delay(Timeout.Infinite, token); }
    finally { cancelled.TrySetResult(); }
});
await fired.Task.WaitAsync(TimeSpan.FromSeconds(2));
await Task.Delay(30);
Check(calls == 1);
testMod.Transition(settingsWorld, false);
Bridge.SetSession(null);
await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
try { retained.Write("limit", 42); throw new Exception("Stale settings accepted"); }
catch (OperationCanceledException) { }
var laterWorld = Bridge.SetSession([settingsBlock])! with { StorageId = settingsWorld.StorageId };
testMod.Transition(laterWorld, true);
var later = testMod.Blocks().Single();
Check(later.Id != selected.Id && later.Settings.Read("limit", -1) == 41);
Check(fleet36.MiningOrders.Single() is {RemainingKg:4,Priority:95});
testMod.Settings.Delete("MiningOrders.v1");
Console.WriteLine("Concurrent mining claims, release, live edits and persistence passed.");
Check(fleet36.MiningShuttles.Length==2 && fleet36.MiningShuttles.All(s=>s.Mission?.Remaining==2 &&
    s.Supply==first16.Supply && s.Mission.Site!=null));
Check(fleet36.MiningSites.Single() is {State:DepositState.Depleted,Passes:1} && fleet36.MiningSites.Single().Position==site16);
testMod.Settings.Delete("MiningSites.v1");
testMod.Settings.Delete("MiningShuttles.v1");
fleet36.SaveShuttle(assignment13);
Check(fleet36.MiningShuttles.Single()==assignment13);
Check(!fleet36.ReadDispatch(home13).Paused);
fleet36.SetDispatch(home13,new(true,97));
Check(fleet36.ReadDispatch(home13)==new ShuttleControl(true,97));
try { fleet36.SetDispatch(home13,new(false,101)); Check(false); } catch(ArgumentException) { }
using(var dashboard14=fleet36.CreateFleetDashboard("routes14")) { }
testMod.Settings.Delete("MiningShuttles.v1");
Console.WriteLine("Shuttle phase guards, panel exclusivity and persisted assignment passed.");
var reopened=new MaintenanceLog(later);
Check(new MaintenanceLog(later,Guid.NewGuid()).Read().Sequence==0);
var recovered=reopened.Read();
Check(recovered.Sequence==2 && recovered.Leaking && recovered.Life==usedRod && recovered.LostLitres==1.24m);
Check(!reopened.Record(ServiceAction.SealReplaced).Leaking);
var serviced=reopened.Record(ServiceAction.RodReplaced);
Check(serviced.Life==default && serviced.History[^1].Life==usedRod && serviced.LostLitres==1.24m);
try{service.Record(ServiceAction.Welded);throw new Exception("Stale service log accepted");}
catch(OperationCanceledException){}
Console.WriteLine("Service history, rod life and leak restored across session unload with a new block ID");
later.Settings.Delete("limit");
testMod.Settings.Delete("limit");
testMod.Transition(laterWorld, false);
Bridge.SetSession(null);
Console.WriteLine("Recipe detection, block queries, settings and scheduler passed");

// All fixture DLLs use our own HelloWorld so the test needs no game installation.
var modsFolder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "Manifest-" + Guid.NewGuid().ToString("N")));
void Fixture(string name, string requires = "{}", string minApi = "0.2.0")
{
    File.Copy(typeof(HelloWorld).Assembly.Location, Path.Combine(modsFolder.FullName, name + ".mod.dll"));
    File.WriteAllText(Path.Combine(modsFolder.FullName, name + ".mod.json"),
        $$"""{"id":"{{name}}","version":"1.2.0","minApi":"{{minApi}}","requires":{{requires}}}""");
}
Fixture("Consumer", """{"Provider":"1.2.0"}""");
Fixture("Provider");
Fixture("TooNew", minApi:"99.0.0");
Fixture("Missing", """{"Absent":"1.0.0"}""");
Fixture("WrongVersion", """{"Provider":"2.0.0"}""");
Fixture("CycleA", """{"CycleB":"1.0.0"}""");
Fixture("CycleB", """{"CycleA":"1.0.0"}""");
Fixture("Malformed", "false");
ModManager.Start(modsFolder);
Check(ModManager.Names().SequenceEqual(["Provider","Consumer"]));
string Manage(params string[] command) => ModManager.Manage(command, CancellationToken.None);
FixtureVersionCheck();
void FixtureVersionCheck()
{
    var path = Path.Combine(modsFolder.FullName, "Consumer.mod.json");
    var old = File.ReadAllText(path);
    File.WriteAllText(path, old.Replace("1.2.0","1.3.0"));
    Check(Manage("reload","Consumer").Contains("Restart"));
    File.WriteAllText(path, old);
}
Check(Manage("disable","Provider").Contains("Consumer"));
Check(Manage("reload","Provider").Contains("Consumer"));
Check(Manage("disable","Consumer").EndsWith("disabled."));
Check(Manage("disable","Provider").EndsWith("disabled."));
Check(Manage("enable","Consumer").Contains("Provider"));
Check(Manage("enable","TooNew").Contains("incompatible"));
Check(Manage("enable","Provider").EndsWith("enabled."));
Check(Manage("enable","Consumer").EndsWith("enabled."));
DistributionTests.Run(modsFolder);
ModManager.Shutdown();
Console.WriteLine("Manifest checks passed for ordering, version gates, missing, malformed and cyclic dependencies");
