namespace SE2ML;

/// <summary>Grid-relative cells and face direction, with a world-space hit position.</summary>
public readonly record struct BuilderAlignment(WorldPoint Hit,GridCell Normal,GridCell Intersected,GridCell Placement);

/// <summary>Local build tool sample. Definition and grid IDs are SE2ML IDs. Null indicates
/// an unavailable stage, for example a paste with no single selected block.</summary>
public sealed record CubeBuilderInfo(bool Active,Guid? DefinitionId,long? GridId,bool? UseSymmetry)
{
    /// <summary>True while the fallback symmetry setting awaits SE2 player data replication.</summary>
    public bool WaitingForPlayerData { get; init; }
    public Guid? ToolId { get; init; }
    public bool Pasting { get; init; }
    public bool Precision { get; init; }
    public bool NewGrid { get; init; }
    public bool SettingSymmetry { get; init; }
    public PlacementFailure? Failures { get; init; }
    public bool? CanPlace { get; init; }
    public float? BuildDistance { get; init; }
    public float? MinDistance { get; init; }
    public float? MaxDistance { get; init; }
    public int? SnapSize { get; init; }
    public bool DynamicPlacement { get; init; }
    public CameraMatrix? PreviewTransform { get; init; }
    public CellBounds? PreviewCells { get; init; }
    public BuilderAlignment? Alignment { get; init; }
    public WorldPoint? PreviewPosition { get; init; }
    public bool CreatingBlock => Active && !Pasting && DefinitionId!=null;
}

public sealed partial record SessionInfo
{
    public CubeBuilderInfo? CubeBuilder { get; init; }
}

internal static class CubeBuilderAccess
{
    internal static Func<long,bool,bool>? Symmetry;
    internal static Func<long,float,bool>? Distance;
    internal static bool Within(float value,float? min,float? max) =>
        min.HasValue && max.HasValue && float.IsFinite(value) && value>0 && value>=min.Value && value<=max.Value;
}

public sealed partial class ModContext
{
    public CubeBuilderInfo? CubeBuilder => JobStopping.IsCancellationRequested ? null : Session?.CubeBuilder;

    /// <summary>Changes local build symmetry from a client frame callback. Does not add
    /// grid symmetry planes. The session snapshot refreshes on the next frame.</summary>
    public bool TrySetBuildSymmetry(bool enabled)
    {
        if(JobStopping.IsCancellationRequested ||
            Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer,
                CubeBuilder.UseSymmetry:not null } || viewer==0) return false;
        return Volatile.Read(ref CubeBuilderAccess.Symmetry)?.Invoke(viewer,enabled)==true;
    }

    /// <summary>Adjust the active local block placement distance in metres, within native limits.</summary>
    public bool TrySetBuildDistance(float metres)
    {
        if(JobStopping.IsCancellationRequested ||
            Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer,
                CubeBuilder:{ CreatingBlock:true,BuildDistance:not null } state } || viewer==0 ||
            !CubeBuilderAccess.Within(metres,state.MinDistance,state.MaxDistance)) return false;
        return Volatile.Read(ref CubeBuilderAccess.Distance)?.Invoke(viewer,metres)==true;
    }

    /// <summary>Native aligned grid first. Without alignment use the nearest occupied
    /// grid cell on the local camera ray within ten metres, as for block HUD inspection.</summary>
    public GridInfo? FindBuilderGrid()
    {
        if(JobStopping.IsCancellationRequested) return null;
        if(CubeBuilder is { GridId:long id }) return GetGrid(id);
        if(Session?.Camera?.World is not { } m) return null;
        var from=new WorldPoint(m.M41,m.M42,m.M43);
        var to=new WorldPoint(m.M41-10*m.M31,m.M42-10*m.M32,m.M43-10*m.M33);
        return RaycastBlocks(from,to) is { } hit ? GetGrid(hit.GridId) : null;
    }
}

/// <summary>Discrete local tool state. Preview motion alone does not change this value.
/// CanPlace is a preview verdict, not proof that a block was placed.</summary>
public readonly record struct PlacementState(bool Active, bool Pasting, Guid? DefinitionId,
    long? GridId, GridCell? Cell, bool? CanPlace, bool? Symmetry, bool WaitingForPlayerData)
{
    public PlacementFailure? Failures { get; init; }
    internal static PlacementState? From(CubeBuilderInfo? tool) => tool == null ? null :
        new(tool.Active, tool.Pasting, tool.DefinitionId, tool.GridId, tool.Alignment?.Placement,
            tool.CanPlace, tool.UseSymmetry, tool.WaitingForPlayerData) { Failures=tool.Failures };
}

public sealed partial class ModContext
{
    /// <summary>Current local preview, or null when there is no client sample.</summary>
    public PlacementState? Placement => PlacementState.From(CubeBuilder);

    /// <summary>Deliver the first client sample and subsequent discrete changes, including
    /// loss of the local tool. Dispose to stop early. The subscription ends with the world.</summary>
    public IDisposable OnPlacementChanged(Action<PlacementState?> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        bool first=true;
        PlacementState? previous=null;
        return OnClientFrame(frame =>
        {
            var next=PlacementState.From(frame.Session.CubeBuilder);
            if(!first && previous==next) return;
            first=false;
            previous=next;
            changed(next);
        });
    }
}
