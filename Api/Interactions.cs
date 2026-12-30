using System.Collections.Immutable;

namespace SE2ML;

public enum InteractionAction { None, Manipulate, OpenTerminal, OpenInventory }
public sealed record InteractionMarker(ModelMarker Marker,InteractionAction Primary,InteractionAction Secondary);
public sealed record InteractionTarget(long BlockId,long CharacterId,InteractionMarker Point,
    bool CanActivate,float DistanceLimit,WorldPoint? Hit,WorldPoint? Normal)
{
    // A new native action must not inherit a previous action's pending request.
    internal long Selection { get; init; }
}

public sealed partial record SessionInfo
{
    public InteractionTarget? Interaction { get; init; }
    public long? InteractedBlockId { get; init; }
    public float? InteractionDistance { get; init; }
}

internal static class InteractionAccess
{
    internal static Func<InteractionTarget,InteractionAction,long,CancellationToken,Task<bool>>? Apply;
    internal static InteractionMarker? Describe(ModelMarker marker)
    {
        const InteractionAction use=InteractionAction.Manipulate,terminal=InteractionAction.OpenTerminal,
            inventory=InteractionAction.OpenInventory,none=InteractionAction.None;
        // Use the dummy type from the definition, never a substring in an arbitrary dummy name.
        return marker.Type?.ToLowerInvariant() switch
        {
            "useterminal" or "useproduction"=>new(marker,terminal,none),
            "useinventory" or "useconveyor"=>new(marker,inventory,none),
            "usedoor" or "usepowerable" or "usepilotable" or "usehealingdevice" or "userespawnpoint"
                or "usetoolbarslot" or "usetank" or "useitemslot" or "usebatteryslot" or "usebatteryslotcells"
                or "uselcdpanel" or "usecontracts" or "usetradeterminal"=>new(marker,use,none),
            _=>null
        };
    }
}

public sealed partial class ModContext
{
    public InteractionTarget? Interaction=>!JobStopping.IsCancellationRequested &&
        Session?.Interaction is { } target && Character?.EntityId==target.CharacterId && GetBlock(target.BlockId)!=null
        ? target : null;

    public ImmutableArray<InteractionMarker> GetInteractionMarkers(long id)
    {
        if(JobStopping.IsCancellationRequested || GetBlock(id)==null) return [];
        var points=ImmutableArray.CreateBuilder<InteractionMarker>();
        var selected=Interaction is { } current && current.BlockId==id ? current.Point : null;
        if(GetBlockModel(id) is { } model)
        {
            foreach(var marker in model.Dummies)
            {
                if(selected?.Marker.Name==marker.Name) { points.Add(selected); selected=null; }
                else if(InteractionAccess.Describe(marker) is { } point) points.Add(point);
            }
        }
        if(selected!=null) points.Add(selected);
        return points.ToImmutable();
    }

    /// <summary>Request one discrete action on the selected local block. Rechecks selection on the client scene.</summary>
    public async Task<bool> UseInteractionAsync(InteractionTarget target,InteractionAction action,
        CancellationToken cancel=default)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancel);
        linked.Token.ThrowIfCancellationRequested();
        if(action==InteractionAction.None || !target.CanActivate || Interaction!=target ||
            action!=target.Point.Primary && action!=target.Point.Secondary ||
            Character is not { IsAlive:true,IdentityId:long identity } || identity==0 ||
            Session?.LocalPlayerId!=identity || !BlockSystems.CanEdit(this,target.BlockId) ||
            Volatile.Read(ref InteractionAccess.Apply) is not { } handler) return false;
        return await handler(target,action,identity,linked.Token).ConfigureAwait(false);
    }
}
