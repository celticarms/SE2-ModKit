using Keen.Game2.Simulation.WorldObjects.CubeGrids.Damage;
using Keen.VRage.Core.Game.Components;
using Keen.Game2.Client.GameSystems.Blueprints;
using Keen.Game2.Simulation.Utils;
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
    private async Task PlaceStudioBlock(string worldName)
    {
        const string prefix="-se2studio:";
        var args=Environment.GetCommandLineArgs();
        var request=args.FirstOrDefault(a=>a.StartsWith(prefix,StringComparison.Ordinal));
        if(request==null || Interlocked.Exchange(ref studioConsumed,1)!=0)return;
        LoaderRuntime.Log($"Studio world '{worldName}', grids {nextGrid}, role {ServerRole()}");
        if(!args.Contains("-startContent:EmptyWorld") || !Guid.TryParseExact(request[prefix.Length..],"D",out var prefab)
            || nextGrid!=0 || ServerRole()!=NetworkRole.SinglePlayer ||
            worldName.Length!=0 && !worldName.StartsWith("Empty World",StringComparison.OrdinalIgnoreCase)){
            LoaderRuntime.Log("Studio placement skipped outside the empty test session.");
            return;
        }
        try
        {
            var scene=Session.Scene;
            for(int attempt=0;attempt<60 && !closed;attempt++){
                await Task.Delay(500).ConfigureAwait(false);
                if(closed)return;
                var camera=CameraObserver.Current;
                if(camera==null)continue;
                var aim=await camera.Aim().ConfigureAwait(false);
                if(aim.direction.LengthSquared()<.9)continue;
                await scene.MoveToDCS();
                if(closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading || nextGrid!=0 ||
                    ServerRole()!=NetworkRole.SinglePlayer)return;
                // The server can start before the new world's display name has been assigned.
                if(worldName.Length==0){
                    worldName=FindWorld?.Invoke(Session)?.DisplayName ?? "";
                    if(worldName.Length==0)continue;
                    if(!worldName.StartsWith("Empty World",StringComparison.OrdinalIgnoreCase))return;
                    LoaderRuntime.Log($"Studio confirmed delayed world name '{worldName}'.");
                }
                var builder=new GridBuilder(Session);
                string blueprint=$"{prefab:D}|0|0|0|0|0|0.5|0|4|1|\n";
                var jointArg=args.FirstOrDefault(a=>a.StartsWith("-se2joint:",StringComparison.Ordinal));
                if(jointArg!=null){
                    if(!int.TryParse(jointArg[10..],out int offset) || offset is <6 or >25)
                        throw new ArgumentException("Invalid joint rig height.");
                    blueprint+=$"b22450b6-ad1d-4902-a768-f54adb49516f|0|{-offset}|0|0|0|0.5|0|4|1|\n";
                    if(args.Contains("-se2pair")){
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
                using var reader=new StreamReader(new MemoryStream(System.Text.Encoding.ASCII.GetBytes(blueprint)));
                var forward=Vector3.Normalize((Vector3)aim.direction+Vector3.UnitX*.4f);
                var up=Math.Abs(forward.Y)>.95f?Vector3.UnitZ:Vector3.UnitY;
                if(!LegacyBlueprintImporterComponent.ImportGridFromFile(builder,aim.origin+aim.direction*((args.Contains("-se2glow") || args.Contains("-se2signals")) && rig==null ? 8 : 16),
                    Quaternion.CreateFromForwardUp(forward,up),jointArg!=null || args.Contains("-se2building")?BodyArgs.Motion.Static:BodyArgs.Motion.Dynamic,reader))
                    throw new InvalidOperationException("Studio prefab rejected.");
                var owner=LocalIdentity();
                if(owner.IsValid())builder.SetOwner(owner);
                builder.SetName("Block Studio");
                builder.SetDampeners(true);
                var grid=builder.BuildOne();
                LoaderRuntime.Log($"Studio placed {prefab} on {grid.DebugName}");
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
