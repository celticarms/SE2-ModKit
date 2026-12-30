using Keen.Game2.Client.GameSystems.CameraSystems;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Simulation.GameSystems.GameTimes;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Render;
using Keen.VRage.DCS.Components;
using Keen.VRage.Input;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private void OpenSession(string name, IEnumerable<CubeBlockComponent> initial)
    {
        var definitions=new Dictionary<Guid,BlockDefinitionInfo>();
        var renderers=new Dictionary<Guid,CubeRender?>();
        try { ReadCubeRenderers(renderers); }
        catch(Exception ex) { renderers.Clear(); Report(ex); }
        void Add(CubeBlockDefinition definition)
        {
            if(definitions.ContainsKey(definition.Guid)) return;
            var size=definition.BoundingBox.GetSizeIncludingMax();
            string subtype=definition.DebugNameShort;
            if(string.IsNullOrEmpty(subtype)) subtype=definition.Guid.ToString("N");
            string? display=null;
            try { display=definition.UIData.Name.EvaluateText(); }
            catch(Exception) { /* Some non-placeable definitions have no localized name. */ }
            if(string.IsNullOrWhiteSpace(display)) display=definition.BlockKind?.Name.ToString() ?? subtype;
            CubeGeometry? geometry=null;
            try { geometry=ReadCubeGeometry(definition,renderers.GetValueOrDefault(definition.Guid)); }
            catch(Exception ex) { Report(ex); }
            definitions.Add(definition.Guid,new(definition.Guid,subtype,display,
                new(size.X,size.Y,size.Z),definition.Mass,definition.PCU,definition.MaxHealth,
                definition.MinFunctionalBuildProgress,definition.CreativeOnly) { Geometry=geometry });
        }
        void TryAdd(CubeBlockDefinition def)
        {
            try { Add(def); }
            catch(Exception ex) { Report(ex); }
        }
        try
        {
            foreach(var def in Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<CubeBlockDefinition>())
                TryAdd(def);
        }
        catch(Exception ex) { LoaderRuntime.Log($"Definition catalog limited to available blocks: {ex.Message}"); }
        foreach(var block in initial) TryAdd(block.Definition);
        // The server observer belongs to the in-process local host. Optional services
        // may still be initializing when a world starts.
        var role=ServerRole();
        Volatile.Write(ref ActivePeers,peers);
        LoaderRuntime.Log($"Network role {role}, multiplayer flag {Keen.Game2.Simulation.GameFeatureConfig.MultiplayerEnabled}");
        SessionInfo info=new(name,true,false,null,null,null,null,null)
        {
            GameVersion=typeof(GameTimeSessionComponent).Assembly.GetName().Version,
            LocalOnly=role==NetworkRole.SinglePlayer,Role=role,
            LocalPlatformId=ClientObserver.ReadPlatformId(Session)
        };
        try
        {
            var time=Session.SessionComponents.TryGet<GameTimeSessionComponent>();
            var mode=Session.SessionComponents.TryGet<GameModeSessionComponent>();
            info=info with { Creative=mode?.CreativeGlobal,Elapsed=time?.FrameTime,GameTime=time?.CurrentGameTime };
        }
        catch(Exception ex) { LoaderRuntime.Log($"Initial session details unavailable: {ex.Message}"); }
        try { info=info with { Configuration=ClientOptions.Read(info.Configuration) }; }
        catch(Exception ex) { LoaderRuntime.Log($"Initial configuration unavailable: {ex.Message}"); }
        try { info=info with { Planets=WorldPlanets.Capture(Session.SessionComponents.TryGet<Keen.VRage.Voxels.Components.PlanetTrackerSessionComponent>()) }; }
        catch(Exception ex) { LoaderRuntime.Log($"Initial planets unavailable: {ex.Message}"); }
        try { ReadModelCatalog(); }
        catch(Exception ex) { LoaderRuntime.Log($"Model catalog limited to placed blocks: {ex.Message}"); }
        try { info=info with { RecipeCatalog=ReadRecipes() }; }
        catch(Exception ex) { LoaderRuntime.Log($"Recipe catalog unavailable: {ex.Message}"); }
        try { info=info with { Specializations=ReadSpecializations() }; }
        catch(Exception ex) { LoaderRuntime.Log($"Specialized definitions unavailable: {ex.Message}"); }
        info=info with { Texts=LocalTextReader.Read(info.Texts,info.Configuration.Culture) };
        info=WithCharacterAndVariantDefinitions(info,definitions);
        info=WithMaterialDefinitions(info);
        info=WithMassEdits(info,definitions);
        ClientAccess.Open(info,definitions.Values);
        LoaderRuntime.Log($"Session catalog ready: {definitions.Count} cube block definitions.");
    }
}

public sealed partial class ClientObserver : SessionComponent
{
    private InputDeviceManager? devices;
    private MeshBuilder2D? canvas;
    private CameraComponent? camera;
    private volatile bool closed;
    private int pending;
    private bool logged, cameraWarning;
    private long? firstFrame;
    private readonly List<HudText> text=[];
    private readonly List<DrawShape> shapes=[];
    private ClientGui? gui;
    private FrameText? frameText;
    private bool shapesFailed, shapesLogged;

    protected override void OnSessionLoaded()
    {
        try { gui=new ClientGui(Session.ExternalServices.TryGet<Keen.VRage.UI.Screens.IScreenManager>()); }
        catch(Exception ex) { LoaderRuntime.Log($"GUI tracking unavailable: {ex.Message}"); }
        devices=Session.ExternalServices.TryGet<IInputManager>()?.DeviceManager;
        ModContext.NativeTerminal=OpenCharacterTerminal;
        OpenProjectiles();
        Volatile.Write(ref InteractionAccess.Apply,Interact);
        Volatile.Write(ref GridTargetAccess.Request,TargetAtReticle);
        try
        {
            var engine=Singleton<VRageCore>.Instance.Engine;
            bool Accepts() => !closed && Volatile.Read(ref chatDialog)==null && (gui?.GameplayInput==true || HudCursor.Captured!=null && gui?.CanEdit==true);
            if(devices!=null && engine.TryGet<Keen.VRage.Input.EngineComponents.InputEngineComponent>()?.InputMethodEditor is { } editor)
                frameText=new(h=>editor.TextEntered+=h,h=>editor.TextEntered-=h,Accepts);
            else if(devices!=null && engine.FirstOrDefault<Keen.VRage.Core.Platform.IPlatformInput>()?.DefaultInputMethodEditor is { } fallback)
                frameText=new(h=>fallback.TextEntered+=h,h=>fallback.TextEntered-=h,Accepts);
        }
        catch(Exception ex) { LoaderRuntime.Log($"Text input unavailable ({ex.GetType().Name})."); }
        var factory=Session.ExternalServices.TryGet<IMeshBuilderFactory>();
        try { canvas=factory?.CreateMeshBuilder2D(MeshBuilder2D.Type.UI3D,100,"SE2ML HUD"); }
        catch(Exception ex) { LoaderRuntime.Log($"HUD initialization failed: {ex.Message}"); }
        OpenRemoteSession();
        if(devices!=null) devices.OnBeforeProcessInput+=Process;
        LoaderRuntime.Log($"Client services keyboard={devices!=null} HUD={canvas!=null}");
    }

    protected override void OnBeforeSessionUnloaded()
    {
        closed=true;
        if(remote) { LoaderRuntime.PublishSession(null); ClientAccess.Close(); }
        if(ModContext.NativeTerminal?.Target==this) ModContext.NativeTerminal=null;
        CloseProjectiles();
        lastUse=null;
        if(InteractionAccess.Apply?.Target==this) Volatile.Write(ref InteractionAccess.Apply,null);
        if(GridTargetAccess.Request?.Target==this) Volatile.Write(ref GridTargetAccess.Request,null);
        frameText?.Dispose();
        frameText=null;
        CloseArmorEdges();
        CloseEntityRendering();
        CloseLcdFrames();
        if(devices!=null) devices.OnBeforeProcessInput-=Process;
        devices=null;
        pads.Clear();
        ReleaseGameControls();
        ReleaseCubeBuilder();
        CloseChat();
        ClearCharacterInventory();
        gui?.Dispose();
        gui=null;
        camera=null;
        ReleaseCanvas();
    }

    private void ReleaseCanvas()
    {
        var old=canvas;
        canvas=null;
        try { old?.Dispose(); }
        catch(Exception ex) { LoaderRuntime.Log($"HUD disposal failed: {ex.Message}"); }
    }

    private static CameraMatrix Copy(MatrixD m) =>
        new(m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,
            m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44);

    private CameraInfo? ReadCamera(ClientPlayersSessionComponent? players)
    {
        if(players?.LocalPlayerController?.CameraSystem?.RenderCameraEntity is { } active &&
            Part<CameraComponent>(active) is { Resolution.X: >0,Resolution.Y: >0 } render)
            camera=render;
        if(camera==null || !Session.Entities.Contains(camera.Entity) || camera.Resolution.X<=0)
        {
            camera=null;
            foreach(var entity in Session.Entities)
                if(entity.TryGet<CameraComponent>() is { Resolution.X: >0, Resolution.Y: >0 } found)
                { camera=found; break; }
        }
        if(camera==null || camera.Entity.TryGet<WorldTransformComponent>() is not { } transform) return null;
        return new(camera.Resolution.X,camera.Resolution.Y,camera.FieldOfView,camera.NearPlane,
            Copy((MatrixD)transform.WorldTransform),Copy((MatrixD)camera.ProjectionMatrix));
    }

    private void Process(InputDeviceManager manager)
    {
        if(closed || ClientAccess.Current==null || Interlocked.Exchange(ref pending,1)!=0) return;
        _=UpdateFrame(manager);
    }

    private async Task UpdateFrame(InputDeviceManager manager)
    {
        try
        {
            var observed=ClientAccess.Current;
            var tick=unchecked((long)Singleton<VRageCore>.Instance.FrameCounter);
            firstFrame ??=tick;
            long frame=tick-firstFrame.Value+1;
            GuiState? screen=null;
            UpdateCursor();
            try { screen=gui?.Snapshot(); }
            catch(Exception ex)
            {
                gui?.Dispose();
                gui=null;
                LoaderRuntime.Log($"GUI state unavailable: {ex.Message}");
            }
            var keys=screen?.Focused==false ? default : ClientIO.ReadKeys(manager.Keyboard);
            var editor=HudCursor.Captured;
            var typed=frameText?.Drain() ?? "";
            var mouse=screen?.Focused==false ? default : ClientIO.ReadMouse(manager.Mouse);
            if(editor!=null && gui?.Window is { } window)
            {
                var p=window.ClientMousePosition;
                mouse=mouse with { X=p.X,Y=p.Y };
            }
            var gamepads=ReadPads(manager);
            var scene=Session.Scene;
            if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
            if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
                observed==null || !ReferenceEquals(ClientAccess.Current,observed)) return;
            var current=observed;
            var time=Session.SessionComponents.TryGet<GameTimeSessionComponent>();
            var mode=Session.SessionComponents.TryGet<GameModeSessionComponent>();
            var players=Session.SessionComponents.TryGet<ClientPlayersSessionComponent>();
            long? player=players!=null && players.LocalPlayerIdentity.IsValid() ? (long)players.LocalPlayerIdentity : null;
            CameraInfo? view=null;
            try { view=ReadCamera(players); }
            catch(Exception ex)
            {
                camera=null;
                if(!cameraWarning) LoaderRuntime.Log($"Camera unavailable: {ex.Message}");
                cameraWarning=true;
            }
            var info=current.Session with {
                ConnectedClients=Volatile.Read(ref BlockObserver.ActivePeers)?.Snapshot ?? [],
                Elapsed=time?.FrameTime ?? current.Session.Elapsed,
                GameTime=time?.CurrentGameTime ?? current.Session.GameTime,
                Creative=mode?.CreativeGlobal ?? current.Session.Creative, Camera=view, LocalPlayerId=player,
                Configuration=ReadOptions(current.Session.Configuration,screen,view) };
            info=WithTexts(info);
            info=WithPlanets(info);
            info=WithCharacter(info,players);
            info=WithInteraction(info);
            info=WithCameraController(info,players,current.Session.Camera);
            info=WithCubeBuilder(info,players);
            info=WithGameControls(info,screen?.Focused!=false);
            if(editor==null) UpdateChat(keys,current.Keys,screen);
            ApplyEntityRendering(info);
            ApplyArmorEdges(info);
            FlushProjectiles();
            if(screen!=null && chatDialog!=null) screen=screen with { ChatOpen=true };
            ClientAccess.Tick(frame,info,keys,text,current,mouse,screen,shapes,gamepads,
                chatDialog==null ? typed : "",editor);
            DrawLcdFrames(frame);
            if(!shapesFailed && shapes.Count>0 && view!=null)
            {
                try
                {
                    BillboardRenderer.Draw(shapes,view);
                    if(!shapesLogged)
                    {
                        shapesLogged=true;
                        LoaderRuntime.Log($"First SE2ML billboard batch submitted to SE2 ({shapes.Count} shapes before clipping).");
                    }
                }
                catch(Exception ex)
                {
                    shapesFailed=true;
                    LoaderRuntime.Log($"Billboard drawing disabled: {ex}");
                }
            }
            if(canvas!=null && text.Count>0)
            {
                try
                {
                    ClientIO.Render(text,canvas.AddText);
                    canvas.Commit();
                    if(!logged) { logged=true; LoaderRuntime.Log("First SE2ML HUD text submitted to SE2."); }
                }
                catch(Exception ex)
                {
                    ReleaseCanvas();
                    LoaderRuntime.Log($"HUD unavailable: {ex}");
                }
            }
        }
        catch(Exception ex)
        {
            if(!closed && devices!=null) devices.OnBeforeProcessInput-=Process;
            LoaderRuntime.Log($"Client frame observer stopped: {ex}");
        }
        finally { Volatile.Write(ref pending,0); }
    }
}
