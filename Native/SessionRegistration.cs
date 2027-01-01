using Keen.VRage.DCS.Components;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;

namespace SE2ML.Native;

public sealed class SessionRegistration : CoreSceneComponent, ISessionConfigurator
{
    public SessionRegistration() => LoaderRuntime.Log("Native configurator constructed");

    public void ConfigureSession(SessionBuilder builder)
    {
        LoaderRuntime.Log($"Native ConfigureSession server={builder.IsServer}");
        if (!builder.IsServer)
        {
            try
            {
                var key = Scene.GameServer?.TryGet<Keen.Game2.Game.SessionComponents.WorldSessionComponent>()?.SaveContainerId?.ToString();
                if (BlockObserver.IsSaveKey(key)) ModManager.AttachStorage(key!);
            }
            catch (Exception ex) { LoaderRuntime.Log($"World storage unavailable: {ex.Message}"); }
            builder.SessionComponents.WithComponent<CameraObserver>();
            builder.SessionComponents.WithComponent<AudioObserver>();
            builder.SessionComponents.WithComponent<ClientObserver>();
            return;
        }
        BlockObserver.FindWorld = session => Scene.Entities.Select(e => e.TryGet<Keen.Game2.Game.SessionComponents.WorldSessionComponent>())
            .FirstOrDefault(w => w != null && w.OwnedSession == session);
        builder.SessionComponents.WithComponent<BlockObserver>();
    }
}

public sealed partial class BlockObserver : SessionComponent
{
    public BlockObserver() => LoaderRuntime.Log("Native session component constructed");

    private readonly Dictionary<CubeBlockComponent,long> ids = new(ReferenceEqualityComparer.Instance);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object,GridKey> grids = new();
    private sealed record GridKey(long Id);
    private readonly Dictionary<long,PowerableBlockComponent> powered = new();
    private volatile bool closed;

    private void Bind(CubeBlockComponent block, long id, bool hasInventory)
    {
        ids.Add(block,id);
        if(block.Entity.TryGet<ContractBlockComponent>()!=null)contractBoards[block]=id;
        InteractionPairs.Server.AddOrUpdate(block.Entity,new(id));
        TrackDevice(block,id);
        TrackEntity(block,id);
        TrackConnection(block,id);
        TrackOwner(block,id);
        TrackTextSurfaces(block,id);
        if(hasInventory) TrackInventories(block,id);
        TrackModel(block);
        TrackRenderBlock(block,id);
        if (Converter(block) is { } converter)
        {
            machines.Add(id,converter);
            TrackProduction(id,converter);
        }
        if (block is PowerableBlockComponent power) powered.Add(id,power);
        try { Watch(block, id); }
        catch (Exception ex) { Report(ex); }
    }

    private async Task<bool> EditEnabled(long id,long player,bool expected,bool value,CancellationToken token)
    {
        return (bool)await Dispatch(id,(read,set)=>
        {
            token.ThrowIfCancellationRequested();
            if(ClientAccess.Current?.Session is not { LocalOnly:true,HasServerAuthority:true } session ||
                session.LocalPlayerId!=player || !MayUseUnrestricted(id,player) || read().Enabled!=expected)
                return false;
            if(expected!=value) set(value);
            var final=read();
            if(DeviceAccess.Current.TryGetValue(id,out var snapshot))
                DeviceAccess.Current.TryUpdate(id,snapshot with { Enabled=final.Enabled,Working=final.Working },snapshot);
            return final.Enabled==value;
        });
    }

    private async Task<object> Dispatch(long id, Func<Func<PowerState>,Action<bool>,object> action)
    {
        if (closed) throw new InvalidOperationException("Session closed.");
        var scene = Session.Scene;
        await scene.MoveToDCS();
        if (closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading)
            throw new InvalidOperationException("Server simulation unavailable.");
        if (!powered.TryGetValue(id,out var block) || block.IsDestroyed)
            throw new InvalidOperationException("Missing, removed or non-powerable block.");
        LoaderRuntime.Log($"Power access ID {id} grid {block.Grid.DisplayName}");
        return action(() => new PowerState(block.Enabled,block.Working,block.Supplied),
            enabled => block.Enabled = enabled);
    }

    internal static Func<Session,Keen.Game2.Game.SessionComponents.WorldSessionComponent?>? FindWorld;
    internal static bool IsSaveKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && !key.StartsWith("$Content:",StringComparison.OrdinalIgnoreCase);

    private bool awaitingSave;
    private long nextSaveCheck;
    private void CheckSaveKey()
    {
        if(!awaitingSave || Environment.TickCount64<nextSaveCheck) return;
        nextSaveCheck=Environment.TickCount64+500;
        try
        {
            var key=FindWorld?.Invoke(Session)?.SaveContainerId?.ToString();
            if(!IsSaveKey(key)) return;
            awaitingSave=false;
            ModManager.AttachStorage(key!);
        }
        catch(Exception ex) { Report(ex); }
    }
    private long nextGrid;
    private int errors;

    private BlockInfo Read(CubeBlockComponent block)
    {
        var grid = grids.GetValue(block.Grid, _ => new GridKey(++nextGrid));
        var min = block.AABB.Min;
        var max = block.AABB.Max;
        var name = block.Definition.BlockKind?.Name.ToString() ?? block.Definition.Guid.ToString();
        var surfaces = 0;
        foreach (var component in block.Entity.Components)
            if (component is Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lcd.LcdMultiPanelComponent lcd)
                surfaces += lcd.SurfaceCount;
        return new BlockInfo(0,grid.Id,block.Definition.Guid,block.GetType().Name) {
            GridName = block.Grid.DisplayName.ToString(),
            HasPower = block is PowerableBlockComponent,
            HasInventory = block.Entity.Components.Any(c => c is Keen.Game2.Simulation.WorldObjects.Items.InventoryComponent),
            LcdSurfaces = surfaces,
            HasProduction = Converter(block) != null,
            Properties = new(name,new(min.X,min.Y,min.Z),new(max.X,max.Y,max.Z),
                block.BuildProgress,block.HealthIntegrity,block.AbsoluteHealth)
        };
    }

    private void Report(Exception ex)
    {
        if (++errors <= 3) LoaderRuntime.Log($"Native block read failed: {ex}");
    }

    protected override void OnSessionLoaded()
    {
        LoaderRuntime.Log("Native session loaded");
        var initial = new List<CubeBlockComponent>();
        var blocks = new List<BlockInfo>();
        foreach (var entity in Session.Entities)
        foreach (var item in entity.Components)
        {
            if (item is not CubeBlockComponent block || block.Grid == null || block.Definition == null) continue;
            try
            {
                blocks.Add(Read(block));
                initial.Add(block);
            }
            catch (Exception ex) { Report(ex); }
        }
        LoaderRuntime.Log($"Native session observed {blocks.Count} blocks on {nextGrid} grids");
        Volatile.Write(ref ProductionAccess.Handler,Production);
        Volatile.Write(ref FactoryAccess.Pull,Pull);
        Volatile.Write(ref FactoryAccess.Diagnose,Diagnose);
        Volatile.Write(ref FactoryAccess.Cockpit,SetCockpitOptions);
        Volatile.Write(ref FactoryAccess.Latch,Latch);
        Volatile.Write(ref FactoryAccess.Pilot,PilotPulse);
        Volatile.Write(ref FactoryAccess.Thrust,SetThrust);
        Volatile.Write(ref UpgradeAccess.Change,ChangeUpgrade);
        Volatile.Write(ref PowerAccess.Dispatch,Dispatch);
        Volatile.Write(ref PowerAccess.Edit,EditEnabled);
        Volatile.Write(ref BlockNaming.Access,NameBlock);
        Volatile.Write(ref EntityNaming.Apply,RenameEntity);
        ObserveEconomy(true);
        SessionQueries.Mission=ReadMission;
        SessionQueries.Permissions=ReadPermissions;
        SessionQueries.Transfer=RequestTransfer;
        Volatile.Write(ref GridConversion.Apply,ConvertGrid);
        Volatile.Write(ref ProjectileAccess.Shoot,ShootProjectile);
        Volatile.Write(ref Inspection.Inspect,InspectBlock);
        Volatile.Write(ref StationAccess.Craft,Craft);
        Volatile.Write(ref Operations.Queue,ManageQueue);
        Volatile.Write(ref Operations.Hud,WriteHud);
        Volatile.Write(ref Operations.Route,Route);
        Volatile.Write(ref Operations.RouteTrial,(r,t)=>TrialCore(r.Source,r.Targets[0],r.Item,r,t));
        Volatile.Write(ref Operations.RecipeTrial,(id,recipe,viewer,t)=>CraftCore(id,recipe,1,true,viewer,t));
        Volatile.Write(ref StationAccess.Panel,Panel);
        Volatile.Write(ref InventoryAccess.Scan,ScanInventories);
        Volatile.Write(ref InventoryAccess.ScanGrid,ScanGrid);
        Volatile.Write(ref ConveyorSearch.Find,FindPath);
        Volatile.Write(ref InventoryReservation.Reserve,ReserveInventory);
        Volatile.Write(ref InventoryAccess.Trial,TrialTransfer);
        Volatile.Write(ref InventoryAccess.Move,Transfer);
        Volatile.Write(ref InventoryAccess.Edit,EditInventory);
        Volatile.Write(ref InventoryAccess.SetGas,SetGasLevel);
        Volatile.Write(ref SuitGasAccess.Set,SetSuitGas);
        string? key = null;
        string name = "";
        try
        {
            var world=FindWorld?.Invoke(Session);
            key=world?.SaveContainerId?.ToString();
            name=world?.DisplayName ?? "";
            if(world?.Pause is { } pause) ClientAccess.ReadPause=()=>pause.IsPaused;
        }
        catch (Exception ex) { LoaderRuntime.Log($"World storage unavailable: {ex.Message}"); }
        awaitingSave=!IsSaveKey(key);
        if(awaitingSave) key=null;
        LoaderRuntime.Log($"World storage available: {!string.IsNullOrWhiteSpace(key)}");
        Volatile.Write(ref ModelAccess.Move,MoveSubpart);
        Volatile.Write(ref WarheadAccess.Request,ControlWarhead);
        OpenButtons();
        OpenResourceSinks();
        OpenMissiles();
        OpenRadio();
        OpenGasTanks();
        Volatile.Write(ref FlightDeviceAccess.Pump,PumpGas);
        Volatile.Write(ref FlightDeviceAccess.Execute,FlightDevice);
        OpenPowerTimers();
        ModuleAccess.Edit=ServiceModule;
        DeformationAccess.Change=ChangeShape;
        ConstructionAccess.Change=ChangeConstruction;
        OpenProjects();
        OpenGravity();
        OpenVoxels();
        OpenTerminalActions();
        Volatile.Write(ref DamageAccess.Apply,ApplyDamage);
        Volatile.Write(ref PhysicsAccess.Apply,ApplyGridImpulse);
        Volatile.Write(ref LightAccess.Write,WriteLight);
        OpenWorldRules();
        OpenWeather();
        SampleWorldRules();
        SampleOwners();
        Volatile.Write(ref RayIndex.Query,QueryScene);
        OpenSession(name,initial);
        OpenFloatingObjects();
        OpenFacilities();
        LoaderRuntime.PublishSession(blocks.ToArray(),(index,id) => Bind(initial[index],id,blocks[index].HasInventory),key,()=>
        {
            PrimeInventories();
            SampleConnections();
            try { SampleResources(); } catch(Exception ex) { Report(ex); }
            SampleTerminalGroups();
            SampleProjections();
        });
        Session.OnEntityAddedToScene.Add(Added);
        Session.OnEntityRemovedFromScene.Add(Removed);
        LoaderRuntime.Log($"Device snapshots ready: {instruments.Count} functional blocks.");
        _=PlaceStudioBlock(name);
        _=RefreshDevices();
        _=RefreshGrids();
        _=RefreshInventories();
        LoaderRuntime.Log("Native block listeners ready");
        if (Environment.GetEnvironmentVariable("SE2ML_REFINERY_TEST") == "Concordia-3")
            _ = CompareRefineries();
    }

    private void Added(Entity entity)
    {
        TrackFloatingObject(entity);
        TrackSafeZone(entity);
        TrackWeather(entity);
        foreach (var item in entity.Components)
        {
            if (item is not CubeBlockComponent block || ids.ContainsKey(block) || block.Grid == null) continue;
            try
            {
                var info = Bridge.AddBlock(Read(block));
                if (info == null) continue;
                Bind(block,info.Id,info.HasInventory);
                ObserveTransfer(info,entity,true);
                LoaderRuntime.PublishBlock(info,true);
            }
            catch (Exception ex) { Report(ex); }
        }
    }

    private void Removed(Entity entity)
    {
        ForgetSafeZone(entity);
        ForgetWeather(entity);
        ForgetFloatingObject(entity);
        foreach (var item in entity.Components)
        {
            if (item is not CubeBlockComponent block || !ids.Remove(block,out var id)) continue;
            InteractionPairs.Server.Remove(entity);
            Unwatch(id);
            DetachCondition(block);
            foreach(var key in pulls.Keys.Where(k=>k.Item1.BlockId==id).ToArray())ReleasePull(key);
            ForgetInventories(id);
            ForgetOwner(block,id);
            ForgetTextSurfaces(id);
            ForgetConnection(id);
            ForgetResources(id);
            ForgetTimer(id);
            ForgetButtons(id);
            radios.Remove(id);
            gasTanks.Remove(id);
            ForgetRenderBlock(id);
            warheads.Remove(id);
            instruments.Remove(id);
            DeviceAccess.Current.TryRemove(id,out _);
            RecipeAccess.Machines.TryRemove(id,out _);
            ForgetUpgrades(id);
            machines.Remove(id);
            powered.Remove(id);
            var info = Bridge.RemoveBlock(id);
            if (info != null)
            {
                ObserveTransfer(info,entity,false);
                ForgetEntity(info);
                LoaderRuntime.PublishBlock(info,false);
            }
        }
    }

    protected override void OnBeforeSessionUnloaded()
    {
        Interlocked.CompareExchange(ref ActivePeers,null,peers);
        Volatile.Write(ref UpgradeAccess.Change,null);
        Volatile.Write(ref FactoryAccess.Pull,null);
        Volatile.Write(ref FactoryAccess.Diagnose,null);
        Volatile.Write(ref FactoryAccess.Cockpit,null);
        Volatile.Write(ref FactoryAccess.Latch,null);
        Volatile.Write(ref FactoryAccess.Pilot,null);
        Volatile.Write(ref FactoryAccess.Thrust,null);
        foreach(var key in pulls.Keys.ToArray())ReleasePull(key);
        RefreshUpgrades(true);
        CloseMassEdits();
        CloseTextSurfaces();
        closed = true;
        CloseFacilities();
        CloseFloatingObjects();
        FindWorld = null;
        Volatile.Write(ref RayIndex.Query,null);
        CloseGravity();
        Volatile.Write(ref DamageAccess.Apply,null);
        Volatile.Write(ref LightAccess.Write,null);
        Volatile.Write(ref PhysicsAccess.Apply,null);
        damageTargets.Clear();
        CloseTerminalActions();
        CloseVoxels();
        CloseConnections();
        OwnershipAccess.Clear();
        WorldRuleAccess.Clear();
        CloseWeather();
        RayIndex.Clear();
        HudBlockAccess.Clear();
        ClientAccess.Close();
        instruments.Clear();
        Volatile.Write(ref WarheadAccess.Request,null);
        warheads.Clear();
        CloseRadio();
        ClosePowerTimers();
        if(ModuleAccess.Edit?.Target==this)ModuleAccess.Edit=null;
        if(DeformationAccess.Change?.Target==this)DeformationAccess.Change=null;
        if(ConstructionAccess.Change?.Target==this)ConstructionAccess.Change=null;
        if(FlightDeviceAccess.Execute?.Target==this)Volatile.Write(ref FlightDeviceAccess.Execute,null);
        if(FlightDeviceAccess.Pump?.Target==this)Volatile.Write(ref FlightDeviceAccess.Pump,null);
        CloseGasTanks();
        CloseMissiles();
        CloseButtons();
        CloseResourceSinks();
        DeviceAccess.Current.Clear();
        foreach(var block in ids.Keys) DetachCondition(block);
        foreach(var grid in entityGrids.Values) StopWatchingGrid(grid);
        pendingSplits.Clear();
        gridMerges.Clear();
        entityGrids.Clear();
        ProjectionAccess.Clear();
        ProjectAccess.Clear();
        EntityAccess.Clear();
        CloseInventories();
        Volatile.Write(ref ModelAccess.Move,null);
        hierarchies.Clear();
        CloseRenderBlocks();
        RenderAccess.Reset();
        ModelAccess.Children.Clear();
        ModelAccess.ByDefinition.Clear();
        foreach (var id in listeners.Keys.ToArray()) Unwatch(id);
        Volatile.Write(ref BlockNaming.Access,null);
        Volatile.Write(ref EntityNaming.Apply,null);
        ObserveEconomy(false);
        SessionQueries.Mission=null;
        SessionQueries.Permissions=null;
        SessionQueries.Transfer=null;
        Volatile.Write(ref GridConversion.Apply,null);
        Volatile.Write(ref ProjectileAccess.Shoot,null);
        Volatile.Write(ref Inspection.Inspect,null);
        Volatile.Write(ref StationAccess.Craft,null);
        Volatile.Write(ref Operations.Queue,null);
        Volatile.Write(ref Operations.Hud,null);
        Volatile.Write(ref Operations.Route,null);
        Volatile.Write(ref Operations.RouteTrial,null);
        Volatile.Write(ref Operations.RecipeTrial,null);
        Volatile.Write(ref StationAccess.Panel,null);
        screens.Clear();
        Volatile.Write(ref InventoryAccess.Scan,null);
        Volatile.Write(ref InventoryAccess.ScanGrid,null);
        Volatile.Write(ref ConveyorSearch.Find,null);
        Volatile.Write(ref InventoryReservation.Reserve,null);
        Volatile.Write(ref InventoryAccess.Trial,null);
        Volatile.Write(ref InventoryAccess.Move,null);
        Volatile.Write(ref InventoryAccess.Edit,null);
        Volatile.Write(ref InventoryAccess.SetGas,null);
        if(SuitGasAccess.Set?.Target==this) Volatile.Write(ref SuitGasAccess.Set,null);
        Volatile.Write(ref ProductionAccess.Handler,null);
        RecipeAccess.Machines.Clear();
        machines.Clear();
        Volatile.Write(ref PowerAccess.Dispatch,null);
        Volatile.Write(ref PowerAccess.Edit,null);
        powered.Clear();
        Session.OnEntityAddedToScene.Remove(Added);
        Session.OnEntityRemovedFromScene.Remove(Removed);
        ids.Clear();
        grids.Clear();
        LoaderRuntime.PublishSession(null);
    }
}
