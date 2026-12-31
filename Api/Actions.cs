using System.Collections.Immutable;

namespace SE2ML;

/// <summary>A named terminal group on one grid. The block list includes nested groups.</summary>
public sealed record TerminalBlockGroup(long GridId,Guid Id,string Name,ImmutableArray<long> Blocks)
{
    public bool Visible { get; init; }
    public Guid? Parent { get; init; }
    public bool HasChildren { get; init; }
}
public enum TerminalOperation { TogglePower,PowerOn,PowerOff,ToggleDoor,OpenDoor,CloseDoor,StartTimer,StopTimer,TriggerTimer }

internal static class ActionAccess
{
    internal static ImmutableDictionary<long,ImmutableArray<TerminalBlockGroup>> Groups=
        ImmutableDictionary<long,ImmutableArray<TerminalBlockGroup>>.Empty;
    internal static Func<long,long,TerminalOperation,CancellationToken,Task<bool>>? Apply;
}

public sealed partial class ModContext
{
    /// <summary>Group identifiers are scoped to a grid. Names can repeat.</summary>
    public ImmutableArray<TerminalBlockGroup> GetTerminalGroups(long gridId) =>
        JobStopping.IsCancellationRequested ? [] : Volatile.Read(ref ActionAccess.Groups).GetValueOrDefault(gridId,[]);

    private bool OwnsTimerGrid(long id,long viewer) =>
        GetDevice(id)?.Kind==DeviceKind.Timer && OwnsUnrestrictedDeviceGrid(id,viewer);
    private bool OwnsUnrestrictedDeviceGrid(long id,long viewer) =>
        GetBlockOwnership(id) is { UnrestrictedUse:null } owner && owner.OwnerId==viewer && owner.ViewerId==viewer &&
        GetGridOwnership(owner.GridId) is { CanBuild:true } grid && grid.OwnerId==viewer && grid.ViewerId==viewer;

    public bool CanApplyTerminalOperation(long id,TerminalOperation operation)
    {
        if(JobStopping.IsCancellationRequested ||
            Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer } ||
            viewer==0 || (GetBlockOwnership(id) is not { UnrestrictedUse:true } owner || owner.ViewerId!=viewer) &&
            !(operation is TerminalOperation.StartTimer or TerminalOperation.StopTimer or TerminalOperation.TriggerTimer && OwnsTimerGrid(id,viewer)) &&
            !(operation is TerminalOperation.ToggleDoor or TerminalOperation.OpenDoor or TerminalOperation.CloseDoor &&
              OwnershipAccess.OwnsBare(id)) ||
            GetDevice(id) is not { } device || Volatile.Read(ref ActionAccess.Apply)==null) return false;
        return operation switch
        {
            TerminalOperation.PowerOff or TerminalOperation.PowerOn or TerminalOperation.TogglePower => device.Enabled!=null,
            TerminalOperation.ToggleDoor or TerminalOperation.OpenDoor or TerminalOperation.CloseDoor =>
                device is { Working:true,Door:not null },
            TerminalOperation.StartTimer or TerminalOperation.StopTimer or TerminalOperation.TriggerTimer =>
                device is { Kind:DeviceKind.Timer,Working:true } &&
                (operation!=TerminalOperation.TriggerTimer || activatingTimers?.Contains(id)!=true),
            _=>false
        };
    }

    /// <summary>Runs on the server simulation thread. Door and timer success means the command was sent.</summary>
    public async Task<bool> ApplyTerminalOperationAsync(long id,TerminalOperation operation,CancellationToken cancellationToken=default)
    {
        using var source=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancellationToken);
        source.Token.ThrowIfCancellationRequested();
        if(Session?.LocalPlayerId is not long viewer || !CanApplyTerminalOperation(id,operation) ||
            Volatile.Read(ref ActionAccess.Apply) is not { } apply) return false;
        return await apply(id,viewer,operation,source.Token).ConfigureAwait(false);
    }
}
