using Keen.Game2.Simulation.WorldObjects.CubeGrids.Damage;
using Keen.VRage.Core.Game.Components;
using Keen.Game2.Client.GameSystems.Blueprints;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Data;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    // Consume the launch request once, even if loading fails. Never carry it into a later save.
    private static int studioConsumed;

    // Probe in local gravity coordinates. A static prefab above terrain can become dynamic in Survival.
    private bool TryFoundation(Vector3D camera,Vector3 forward,Vector3 across,Vector3D radial,
        long planetId,double span,out Vector3D surface)
    {
        surface=default;
        var physics=Session.SessionComponents.Components.OfType<Keen.VRage.Physics.IPhysics>().First();
        for(int sample=0;sample<32;sample++)
        {
            var spot=sample<5?camera+forward*(16+sample*3)-across*2.5f:
                camera+forward*(float)(32*Math.Cos(sample*Math.PI/16))+across*(float)(32*Math.Sin(sample*Math.PI/16));
            double Height(double offset)
            {
                var from=spot+radial*30+across*(float)offset;
                var hit=QueryPhysics(physics,Point(from),Point(from-radial*350)).FirstOrDefault();
                return hit!=null && hit.EntityId==planetId ? 30-hit.Distance : double.NaN;
            }
            double a=Height(0),b=Height(span);
            if(!double.IsFinite(a+b) || Math.Abs(a-b)>1.3) continue;
            var mid=Height(span/2);
            if(!double.IsFinite(mid) || mid>Math.Max(a,b)+2) continue;
            surface=spot+radial*Math.Min(a,b);
            LoaderRuntime.Log($"Terrain supports {sample} heights {a:F3} {mid:F3} {b:F3}");
            return true;
        }
        return false;
    }
    private async Task PlaceStudioBlock(string worldName)
    {
        const string prefix="-se2studio:";
        var args=Environment.GetCommandLineArgs();
        var request=args.FirstOrDefault(a=>a.StartsWith(prefix,StringComparison.Ordinal));
        if(request==null || Interlocked.Exchange(ref studioConsumed,1)!=0)return;
        LoaderRuntime.Log($"Studio world '{worldName}', grids {nextGrid}, role {ServerRole()}");
        const string liftPrefix="-se2lift:";
        var deckArg=args.FirstOrDefault(a=>a.StartsWith(liftPrefix,StringComparison.Ordinal));
        var lift=deckArg!=null && args.Contains("-se2pair") && args.Contains("-startContent:SurvivalNOFTUE") &&
            args.Any(a=>a.StartsWith("-se2joint:"));
        if((!lift && !args.Contains("-startContent:EmptyWorld")) || !Guid.TryParseExact(request[prefix.Length..],"D",out var prefab)
            || (!lift && nextGrid!=0) || ServerRole()!=NetworkRole.SinglePlayer ||
            worldName.Length!=0 && !worldName.StartsWith(lift?"Quick Start Survival":"Empty World",StringComparison.OrdinalIgnoreCase)){
            LoaderRuntime.Log("Studio placement skipped outside the requested test session.");
            return;
        }
        try
        {
            var scene=Session.Scene;
            if(lift)await Task.Delay(21000).ConfigureAwait(false);
            for(int attempt=0;attempt<60 && !closed;attempt++){
                await Task.Delay(500).ConfigureAwait(false);
                if(closed)return;
                var camera=CameraObserver.Current;
                if(camera==null)continue;
                var aim=await camera.Aim().ConfigureAwait(false);
                if(aim.direction.LengthSquared()<.9)continue;
                await scene.MoveToDCS();
                if(closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading || (!lift && nextGrid!=0) ||
                    ServerRole()!=NetworkRole.SinglePlayer)return;
                // The server can start before the new world's display name has been assigned.
                if(worldName.Length==0){
                    worldName=FindWorld?.Invoke(Session)?.DisplayName ?? "";
                    if(worldName.Length==0)continue;
                    if(!worldName.StartsWith(lift?"Quick Start Survival":"Empty World",StringComparison.OrdinalIgnoreCase))return;
                    LoaderRuntime.Log($"Studio confirmed delayed world name '{worldName}'.");
                }
                var builder=new GridBuilder(Session);
                string blueprint=$"{prefab:D}|0|0|0|0|0|0.5|0|4|1|\n";
                var jointArg=args.FirstOrDefault(a=>a.StartsWith("-se2joint:",StringComparison.Ordinal));
                if(jointArg!=null){
                    if(!int.TryParse(jointArg[10..],out int offset) || offset is <6 or >25)
                        throw new ArgumentException("Invalid joint rig height.");
                    blueprint+=$"b22450b6-ad1d-4902-a768-f54adb49516f|0|{-offset}|0|0|0|0.5|0|4|1|\n";
                    if(!lift && args.Contains("-se2pair")){
                        for(int dx=10;dx<=30;dx+=10)
                            blueprint+=$"b22450b6-ad1d-4902-a768-f54adb49516f|{dx}|{-offset}|0|0|0|0.5|0|4|1|\n";
                        blueprint+=$"{prefab:D}|30|0|0|0|0|0.5|0|4|1|\n";
                    }
                }
                var rig=args.FirstOrDefault(a=>a.StartsWith("-se2rig:",StringComparison.Ordinal));
                if(rig!=null){
                    var fields=rig[8..].Split(',');
                    if(fields.Length!=3 || !int.TryParse(fields[0],out int gap)||gap<10||gap>25||
                        !int.TryParse(fields[1],out int x)||Math.Abs((long)x)>17||
                        !int.TryParse(fields[2],out int z)||Math.Abs((long)z)>17)
                        throw new ArgumentException("Invalid studio rig coordinates.");
                    bool route=args.Contains("-se2route");
                    bool load=args.Contains("-se2load");
                    int below=load?gap+5:gap;
                    var lower=load?"ab50f673-55e2-4888-afc5-84e8e8a63e22":route?"51e6d0e7-6f67-4d22-8204-7b45453dbd1b":"b22450b6-ad1d-4902-a768-f54adb49516f";
                    blueprint+=$"51e6d0e7-6f67-4d22-8204-7b45453dbd1b|{x}|{gap}|{z}|0|0|0.5|0|4|1|\n"+
                        $"{lower}|0|{-below}|0|0|0|0.5|0|4|1|\n";
                    if(args.Contains("-se2building"))
                        blueprint+=$"b0f3d403-87d4-4202-9c2a-a47539f7fd02|{x}|{gap+10}|{z}|0|0|0.5|0|4|1|\n";
                    if(args.Contains("-se2machinery") && args.Contains("-se2building")){
                        // Each mount is one 2.5 m battery wide. Coordinates are prefab pivots in 25 cm cells.
                        foreach(int dx in new[]{-10,10,-20,20,-30,30})
                            blueprint+=$"b22450b6-ad1d-4902-a768-f54adb49516f|{x+dx}|{gap}|{z}|0|0|0.5|0|4|1|\n";
                        void Mount(string prefabId,int dx,int dy)=>
                            blueprint+=$"{prefabId}|{x+dx}|{gap+dy}|{z}|0|0|0.5|0|4|1|\n";
                        Mount("8342bb99-8e28-4f14-a2c1-22620b8d3e4f",-30,10); // Hinge250
                        Mount("0ef0218a-59f2-4aa4-9a5d-14765153176f",-10,6);  // Hinge50
                        Mount("92af4499-bc6d-405c-88d8-06474689f973",30,5);  // Piston500
                        Mount("0e54e80e-5fee-444a-85d3-af0814ffe5fd",10,5);  // Piston150
                        Mount("0eb843c0-f6f5-4d9e-8710-b550614a7760",20,10); // Rotor250
                        Mount("58780319-bab2-4df0-b36c-ff857110b434",-20,6); // Rotor50
                    }
                    LoaderRuntime.Log($"Studio rig cargo {x},{gap},{z}, {(load?"gravity generator":route?"cargo":"battery")} 0,{-below},0");
                }
                string supportBlueprint=blueprint;
                var hydraulic=args.FirstOrDefault(a=>a.StartsWith("-se2station:",StringComparison.Ordinal));
                if(lift && hydraulic!=null){
                    var parts=hydraulic["-se2station:".Length..].Split(',').Select(Guid.Parse).ToArray();
                    if(parts.Length!=4 || parts.Distinct().Count()!=4 || parts.Contains(Guid.Empty))
                        throw new ArgumentException("Expected four different hydraulic prefabs.");
                    int y=-int.Parse(jointArg![10..]);
                    // Pump above the reservoir. The only path to the chamber crosses the straight pipe.
                    foreach(var (index,dy,z) in new[]{(0,10,0),(1,0,0),(2,0,10),(3,0,20)})
                        blueprint+=$"{parts[index]:D}|-10|{y+dy}|{z}|0|0|0.5|0|4|1|\n";
                }
                else if(lift && args.Contains("-se2hydraulics")){
                    int height=int.Parse(jointArg![10..]);
                    foreach(int dx in new[]{-10,-20,-30}){
                        var part=dx==-30?"b22450b6-ad1d-4902-a768-f54adb49516f":"51e6d0e7-6f67-4d22-8204-7b45453dbd1b";
                        blueprint+=$"{part}|{dx}|{-height}|0|0|0|0.5|0|4|1|\n";
                    }
                    blueprint+=$"4465b025-4193-407f-9a2e-b04f0e51271c|-30|{10-height}|0|0|0|0.5|0|4|1|\n";
                }
                using var reader=new StreamReader(new MemoryStream(System.Text.Encoding.ASCII.GetBytes(blueprint)));
                var forward=Vector3.Normalize((Vector3)aim.direction+Vector3.UnitX*.4f);
                var up=Math.Abs(forward.Y)>.95f?Vector3.UnitZ:Vector3.UnitY;
                var origin=aim.origin+aim.direction*((args.Contains("-se2glow") || args.Contains("-se2signals")) && rig==null ? 8 : 16);
                if(lift){
                    if(ClientAccess.Current?.Session is not {Creative:false} session || session.Planets.Length==0)continue;
                    var planet=session.Planets.OrderBy(p=>Vector3D.Distance(origin,new Vector3D(p.Center.X,p.Center.Y,p.Center.Z))-p.MaximumRadius).First();
                    var center=new Vector3D(planet.Center.X,planet.Center.Y,planet.Center.Z);
                    var radial=Vector3D.Normalize(origin-center);
                    LoaderRuntime.Log($"Lift planet {planet.Name} radius {planet.MaximumRadius} camera distance {Vector3D.Distance(center,origin)}");
                    up=(Vector3)radial;
                    forward=Vector3.Normalize(Vector3.Cross(up,Math.Abs(up.Y)<.95?Vector3.UnitY:Vector3.UnitX));
                    var sight=(Vector3)aim.direction;
                    var horizontal=sight-up*Vector3.Dot(sight,up);
                    if(horizontal.LengthSquared()>.01f)forward=Vector3.Normalize(horizontal);
                    var across=Vector3.Normalize(Vector3.Cross(forward,up));
                    if(!TryFoundation(aim.origin,forward,across,radial,planet.EntityId,7.5,out var surface))
                        throw new InvalidOperationException("No level terrain for both supports.");
                    origin=surface+radial*(int.Parse(jointArg![10..])*.25+.65);
                }
                if(!LegacyBlueprintImporterComponent.ImportGridFromFile(builder,origin,
                    Quaternion.CreateFromForwardUp(forward,up),jointArg!=null || args.Contains("-se2building")?BodyArgs.Motion.Static:BodyArgs.Motion.Dynamic,reader))
                    throw new InvalidOperationException("Studio prefab rejected.");
                var owner=LocalIdentity();
                if(owner.IsValid())builder.SetOwner(owner);
                builder.SetName("Block Studio");
                builder.SetDampeners(true);
                if(lift){
                    int count=0;
                    foreach(var block in builder.IterateBlocks())
                        foreach(var joint in block.ObjectBuilders.OfType<ToppedMechanicalBlockObjectBuilder>()){
                            joint.AttachSpawnTopOnSpawn=false;
                            count++;
                        }
                    if(count!=1)throw new InvalidOperationException("Expected one piston on the first support.");
                }
                var grid=builder.BuildOne();
                LoaderRuntime.Log($"Studio placed {prefab} on {grid.DebugName}");
                if(lift){
                    // Independent static supports avoid a second constraint between the same two bodies.
                    var second=new GridBuilder(Session);
                    using var support=new StreamReader(new MemoryStream(System.Text.Encoding.ASCII.GetBytes(supportBlueprint)));
                    var side=Vector3.Normalize(Vector3.Cross(forward,up));
                    if(!LegacyBlueprintImporterComponent.ImportGridFromFile(second,origin+side*7.5f,Quaternion.CreateFromForwardUp(forward,up),BodyArgs.Motion.Static,support))
                        throw new InvalidOperationException("Second lift support rejected");
                    second.SetName("Studio support");
                    if(owner.IsValid())second.SetOwner(owner);
                    second.IterateBlocks().SelectMany(b=>b.ObjectBuilders.OfType<ToppedMechanicalBlockObjectBuilder>())
                        .Single().AttachSpawnTopOnSpawn=false;
                    var other=second.BuildOne();
                    var cap=Guid.Parse(deckArg![liftPrefix.Length..]);
                    var deck=new GridBuilder(Session);
                    string blocks=$"{cap:D}|0|0|0|0|0|0.5|0|4|1|\n{cap:D}|30|0|0|0|0|0.5|0|4|1|\n";
                    for(int dx=0;dx<=30;dx+=10)
                        blocks+=$"51e6d0e7-6f67-4d22-8204-7b45453dbd1b|{dx}|6|0|0|0|0.5|0|4|1|\n";
                    if(args.Contains("-se2turntable"))
                        blocks+="0eb843c0-f6f5-4d9e-8710-b550614a7760|10|16|0|0|0|0.5|0|4|1|\n";
                    using var input=new StreamReader(new MemoryStream(System.Text.Encoding.ASCII.GetBytes(blocks)));
                    if(!LegacyBlueprintImporterComponent.ImportGridFromFile(deck,origin+up*1.25f,Quaternion.CreateFromForwardUp(forward,up),BodyArgs.Motion.Dynamic,input))
                        throw new InvalidOperationException("Lift deck rejected");
                    deck.SetName("Studio platform");
                    if(owner.IsValid())deck.SetOwner(owner);
                    var moving=deck.BuildOne();
                    var motors=connections.Values.Where(e=>e.Block.Grid.Entity==grid || e.Block.Grid.Entity==other).OrderBy(e=>e.Block.Grid.Entity==grid?0:1).Select(e=>e.Link).OfType<PistonComponent>().ToArray();
                    var caps=connections.Values.Where(e=>e.Block.Grid.Entity==moving).OrderBy(e=>e.Block.GetFirstOccupiedCell().X).Select(e=>e.Link).OfType<MechanicalTopComponent>().ToArray();
                    LoaderRuntime.Log($"Lift axes {motors.Length} caps {caps.Length} deck blocks {ids.Keys.Count(x=>x.Grid.Entity==moving)}");
                    if(motors.Length!=2 || caps.Length!=2)throw new InvalidOperationException("Lift needs two bases and two heads.");
                    for(int i=0;i<2;i++)
                        if(motors[i].IsConnected || !motors[i].TryConnect(caps[i]))
                            throw new InvalidOperationException($"Platform coupling {i} rejected.");
                    LoaderRuntime.Log("Lift both supports coupled.");
                    if(args.Contains("-se2arm")){
                        const string rotor="0eb843c0-f6f5-4d9e-8710-b550614a7760",top="6f7503e8-e58b-4ad4-9819-2e685fa1c8dc";
                        const string box="51e6d0e7-6f67-4d22-8204-7b45453dbd1b",battery="b22450b6-ad1d-4902-a768-f54adb49516f";
                        bool transfer=args.Contains("-se2transfer");
                        int gap=int.Parse(jointArg![10..]);
                        var pivot=origin-side*(transfer?20f:17.5f)+up*(transfer?(gap+2)*.25f:2.5f);
                        PistonComponent? slide=null;
                        string Part(string id,int x,int y)=>$"{id}|{x}|{y}|0|0|0|0.5|0|4|1|\n";
                        var joints=new List<HingeComponent>();
                        var heads=new List<MechanicalTopComponent>();
                        void Link(string name,string data,int x,float y,bool fixedBase=false,int z=0){
                            var link=new GridBuilder(Session);
                            using var file=new StreamReader(new MemoryStream(System.Text.Encoding.ASCII.GetBytes(data)));
                            if(!LegacyBlueprintImporterComponent.ImportGridFromFile(link,pivot+side*(x*.25f)+up*(y*.25f)-forward*(z*.25f),
                                Quaternion.CreateFromForwardUp(forward,up),fixedBase?BodyArgs.Motion.Static:BodyArgs.Motion.Dynamic,file))
                                throw new InvalidOperationException($"Arm link rejected {name}");
                            link.SetName("Studio arm "+name);
                            if(owner.IsValid())link.SetOwner(owner);
                            foreach(var motor in link.IterateBlocks().SelectMany(b=>b.ObjectBuilders.OfType<ToppedMechanicalBlockObjectBuilder>()))
                                motor.AttachSpawnTopOnSpawn=false;
                            var body=link.BuildOne();
                            foreach(var e in connections.Values.Where(e=>e.Block.Grid.Entity==body)){
                                if(e.Link is PistonComponent cylinder)slide=cylinder;
                                if(e.Link is HingeComponent drive)joints.Add(drive);
                                if(e.Link is MechanicalTopComponent head)heads.Add(head);
                            }
                            LoaderRuntime.Log($"Arm {name} blocks {ids.Keys.Count(b=>b.Grid.Entity==body)} drives {joints.Count} heads {heads.Count}");
                        }
                        if(transfer){
                            Link("slide",Part(prefab.ToString(),0,0)+Part(battery,0,-gap),0,-gap-2,true);
                            Link("base",Part(cap.ToString(),0,0)+Part(rotor,0,6),0,-6);
                            if(slide==null || !slide.TryConnect(heads.Single()))throw new InvalidOperationException("Shoulder lift coupling failed");
                            heads.Clear();
                        }else Link("base",Part(rotor,0,0)+Part(battery,0,-10)+Part(box,0,-20)+Part(box,0,-30),0,0,true);
                        Link("upper",Part(top,0,0)+Part(battery,0,10)+Part(box,10,10)+Part(rotor,20,10),0,0);
                        Link("forearm",Part(top,0,0)+Part(box,0,10)+Part(box,10,10)+(transfer?Part("e92be08d-cf0a-481a-b25e-e0cff5b122d3",10,4):""),20,10);
                        if(transfer){
                            string pad=Part(box,0,0)+Part(box,0,-10)+Part(box,0,-20)+Part(box,0,-30)+Part(box,0,-40);
                            Link("pickup",pad,30,-2.08f,true);
                            Link("drop",pad,24,-2.08f,true,12);
                            Link("payload",Part(box,0,0),30,7.98f);
                        }
                        for(int i=0;i<2;i++)
                            if(!joints[i].TryConnect(heads[i]))throw new InvalidOperationException($"Arm coupling {i} refused");
                        LoaderRuntime.Log("Arm linked shoulder and elbow");
                    }
                    return;
                }
                if(jointArg!=null || args.Contains("-se2machinery") && args.Contains("-se2building")){
                    await Task.Delay(2000).ConfigureAwait(false);
                    if(closed)return;
                    await scene.MoveToDCS();
                    if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS())return;
                    foreach(var endpoint in connections.Values.ToArray())
                        if(!endpoint.Block.IsDestroyed && endpoint.Block.Grid.Entity==grid &&
                           endpoint.Link is Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.ToppedMechanicalBlockComponent joint && !joint.IsConnected)
                            joint.RequestSpawnTop();
                }
                if(args.Contains("-se2impact") && rig==null && owner.IsValid()){
                    var test=new GridBuilder(Session);
                    using var cargo=new StreamReader(new MemoryStream(System.Text.Encoding.ASCII.GetBytes("51e6d0e7-6f67-4d22-8204-7b45453dbd1b|0|0|0|0|0|0.5|0|4|1|\n")));
                    var side=Vector3.Normalize(Vector3.Cross(forward,up));
                    var above=Vector3.Normalize(Vector3.Cross(side,forward));
                    if(!LegacyBlueprintImporterComponent.ImportGridFromFile(test,aim.origin+aim.direction*16+above*10,
                        Quaternion.CreateFromForwardUp(forward,up),BodyArgs.Motion.Dynamic,cargo))
                        throw new InvalidOperationException("Impact rig rejected.");
                    test.SetOwner(owner);
                    test.SetName("Studio impact sled");
                    test.SetDampeners(false);
                    test.BuildOne();
                }
                if(args.Contains("-se2exercise") && rig==null){
                    bool Active()=>!closed && scene.IsCurrentThreadDCS() && !Session.IsUnloading &&
                        ServerRole()==NetworkRole.SinglePlayer;
                    await Task.Delay(3000).ConfigureAwait(false);
                    if(closed)return;
                    await scene.MoveToDCS();
                    if(!Active())return;
                    var target=ids.Keys.Single(x=>x.Grid.Entity==grid);
                    var id=ids[target];
                    foreach(float stage in new[]{.05f,.3f,.8f,1f}){
                        if(!Active() || !ids.ContainsKey(target) || target.Grid.Entity!=grid)return;
                        target.ChangeBuildProgress(stage-target.EffectiveBuildProgress);
                        LoaderRuntime.Log($"Studio build {id} target {stage} actual {target.BuildProgress}");
                        await Task.Delay(2000).ConfigureAwait(false);
                        if(closed)return;
                        await scene.MoveToDCS();
                    }
                    foreach(float fraction in new[]{.2f,2f}){
                        if(!Active() || !ids.ContainsKey(target) || target.Grid.Entity!=grid ||
                            grid.TryGet<GridDamageReceiverComponent>() is not {} receiver)return;
                        float health=target.AbsoluteHealth;
                        receiver.DealDamage(target,health*fraction);
                        await Task.Delay(2000).ConfigureAwait(false);
                        if(closed)return;
                        await scene.MoveToDCS();
                        if(!Active())return;
                        if(!ids.ContainsKey(target)||target.IsDestroyed){
                            LoaderRuntime.Log($"Studio removed {id} after damage from {health}");return;
                        }
                        LoaderRuntime.Log($"Studio damage {id} health {health} to {target.AbsoluteHealth}");
                    }
                }
                return;
            }
            LoaderRuntime.Log("Studio placement timed out waiting for the camera.");
        }
        catch(Exception ex){LoaderRuntime.Log($"Studio placement failed: {ex}");}
    }
}
