using Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacer;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.VRage.DCS.Components;
using Keen.Game2.Client.GameSystems;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using Keen.VRage.Library.Mathematics;

namespace SE2ML.Native;

public sealed partial class ClientObserver
{
    private bool builderWarning;
    private float? maxBuilderDistance;

    private static BlockPlacerEntityComponent? LocalPlacer(ClientPlayersSessionComponent players)
    {
        if(players.LocalPlayerController is not { } controller) return null;
        foreach(var active in controller.IterateControllables())
        {
            var placer=active as BlockPlacerEntityComponent ?? Part<BlockPlacerEntityComponent>(active.Entity);
            if(placer?.IsActive()==true) return placer;
        }
        return null;
    }

    private BlockPlacerPerPlayerData? BuilderSettings(ClientPlayersSessionComponent players, out bool pending)
    {
        return ReadBuilderSettings(Session.SessionComponents.TryGet<InProcessPerPlayerDataClientSessionComponent>(),
            players.LocalPlayerIdentity,out pending);
    }

    private static BlockPlacerPerPlayerData? ReadBuilderSettings(InProcessPerPlayerDataClientSessionComponent? data,
        IdentityId identity,out bool pending)
    {
        // Local identity can arrive before the replicated per-player data store.
        pending=data is { IsReplicated:false };
        if(data==null || pending || !identity.IsValid()) return null;
        return data.GetPerPlayerData<BlockPlacerPerPlayerData>(identity);
    }

    private void WarnBuilder(Exception ex)
    {
        if(!builderWarning) LoaderRuntime.Log($"Builder observation limited: {ex}");
        builderWarning=true;
    }

    private SessionInfo WithCubeBuilder(SessionInfo info,ClientPlayersSessionComponent? players)
    {
        info=info with { CubeBuilder=null };
        if(players==null || info.LocalPlayerId is not long player || player==0) return info;
        try
        {
            var placer=LocalPlacer(players);
            bool local=info is { LocalOnly:true,IsServer:true,IsDedicated:false };
            try
            {
                InitializePlacementEdits();
                UpdatePlacementEdits(placer,local);
                info=info with { PlacementEdits=local && writeMinimum!=null && refreshDistance!=null ? placementEdits : null };
            }
            catch(Exception ex) { WarnBuilder(ex); }
            bool pending=false;
            bool? symmetry=placer?.Symmetry?.Enabled;
            if(symmetry==null)
                try { symmetry=BuilderSettings(players,out pending)?.Symmetry; }
                catch(Exception ex) { WarnBuilder(ex); }
            long? gridId=null;
            if(placer?.AlignedGrid?.Target is GridPlacementTarget { RootEntity:{ } root } &&
                ObservedEntity(root) is long id && id<0 && EntityAccess.Grids.ContainsKey(-id)) gridId=-id;
            var settings=Session.SessionComponents.TryGet<BlockPlacerSessionComponent>();
            if(placer!=null && !maxBuilderDistance.HasValue)
                try { maxBuilderDistance=Singleton<DefinitionManager>.Instance.GetConfiguration<BlockPlacerConfiguration>()?.MaxDistance; }
                catch(Exception ex) { WarnBuilder(ex); }
            static GridCell Cell(Vector3I value)=>new(value.X,value.Y,value.Z);
            var verdict=placer?.Validation?.CanPlace;
            var state=new CubeBuilderInfo(placer!=null,placer?.ActivePrefab?.Definition?.Guid,gridId,symmetry)
            {
                WaitingForPlayerData=pending,
                ToolId=placer?.Definition.Guid,
                Pasting=placer?.IsPasteMode==true,
                Precision=placer?.IsPrecisionMode==true,
                NewGrid=placer?.NewGridMode==true,
                DynamicPlacement=placer?.Validation?.NewGrid==true && placer.Building?.Static!=true,
                PreviewTransform=placer?.Preview is { PreviewVisible:true } visible ? Copy((MatrixD)visible.PreviewTransform) : null,
                PreviewCells=placer?.ActivePrefab?.AABB is { } box ? new(Cell(box.Min),Cell(box.Max)) : null,
                Alignment=gridId!=null && placer?.Alignment is { HitVoxel:false } alignment ?
                    new(Sample(alignment.HitPosition),Cell(alignment.Normal),Cell(alignment.IntersectedPosition),
                        Cell(alignment.Position)) : null,
                SettingSymmetry=placer?.Symmetry?.Setup!=null,
                BuildDistance=settings?.BuildDistance,
                MinDistance=placer?.Definition.MinBuildDistance,
                MaxDistance=maxBuilderDistance,
                SnapSize=placer?.EffectiveSnapSize,
                CanPlace=verdict is { } result ? result==BuildResultEnum.Success : null,
                Failures=(PlacementFailure?)verdict,
                PreviewPosition=placer?.Preview is { PreviewVisible:true } preview ? Sample(preview.PreviewTransform.Position) : null
            };
            if(CubeBuilderAccess.Symmetry?.Target!=this) Volatile.Write(ref CubeBuilderAccess.Symmetry,SetBuildSymmetry);
            if(CubeBuilderAccess.Distance?.Target!=this) Volatile.Write(ref CubeBuilderAccess.Distance,SetBuildDistance);
            return info with { CubeBuilder=state.WithValidTarget() };
        }
        catch(Exception ex) { WarnBuilder(ex); return info; }
    }

    private bool SetBuildSymmetry(long identity,bool enabled)=>ConfigureBuilder(identity,enabled,null);
    private bool SetBuildDistance(long identity,float metres)=>ConfigureBuilder(identity,null,metres);
    private bool ConfigureBuilder(long identity,bool? symmetryValue,float? distance)
    {
        if(closed || !Session.Scene.IsCurrentThreadDCS() || Session.IsUnloading ||
            ClientAccess.Current?.Session is not { IsServer:true,IsDedicated:false,LocalOnly:true } session ||
            session.LocalPlayerId!=identity) return false;
        try
        {
            var players=Session.SessionComponents.TryGet<ClientPlayersSessionComponent>();
            if(players==null || !players.LocalPlayerIdentity.IsValid() || (long)players.LocalPlayerIdentity!=identity) return false;
            var placer=LocalPlacer(players);
            if(distance is float metres)
            {
                if(placer is not { IsPasteMode:false,ActivePrefab.Definition:not null } ||
                    !CubeBuilderAccess.Within(metres,placer.Definition.MinBuildDistance,maxBuilderDistance) ||
                    Session.SessionComponents.TryGet<BlockPlacerSessionComponent>() is not { } data) return false;
                placer.SetBuildDistance(metres);
                return MathF.Abs(data.BuildDistance-metres)<.001f;
            }
            if(symmetryValue is not bool enabled) return false;
            if(placer?.Symmetry is { } symmetry)
            {
                symmetry.Enabled=enabled;
                return symmetry.Enabled==enabled;
            }
            if(BuilderSettings(players,out _) is not { } settings) return false;
            settings.Symmetry=enabled;
            return settings.Symmetry==enabled;
        }
        catch(Exception ex) { WarnBuilder(ex); return false; }
    }

    private void ReleaseCubeBuilder()
    {
        ClosePlacementEdits();
        if(CubeBuilderAccess.Distance?.Target==this) Volatile.Write(ref CubeBuilderAccess.Distance,null);
        if(CubeBuilderAccess.Symmetry?.Target==this) Volatile.Write(ref CubeBuilderAccess.Symmetry,null);
    }
}
