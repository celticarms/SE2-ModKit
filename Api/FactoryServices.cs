namespace SE2ML;

public sealed record ItemPull(InventoryKey Destination,Guid Item,decimal Amount,TimeSpan Timeout);
public sealed record ItemPullResult(string Status,decimal Remaining,string? NativeState=null);
public sealed record CockpitOptions(bool TargetBasedGyro,bool StallWarningEnabled);
public sealed partial record DeviceInfo
{
    public CockpitOptions? CockpitOptions {get;init;}
}
public sealed record RecipeTransition(long BlockId,bool Started,Guid? Recipe);
public sealed record ConveyorDiagnostic(string Status,ConveyorPath? Path,bool? Accepts=null,bool? CanPull=null,bool? CanPush=null);
internal static class FactoryAccess
{
    internal static Func<ItemPull,long,CancellationToken,Task<ItemPullResult>>? Pull;
    internal static Func<InventoryKey,InventoryKey,Guid,long,CancellationToken,Task<ConveyorDiagnostic>>? Diagnose;
    internal static Func<long,long,CockpitOptions,CockpitOptions,CancellationToken,Task<bool>>? Cockpit;
    internal static Func<long,long,long,CancellationToken,Task<bool>>? Latch;
    internal static Func<long,long,WorldPoint,WorldPoint,CancellationToken,Task<bool>>? Pilot;
    internal static Func<long,long,float,float,CancellationToken,Task<bool>>? Thrust;
}

public sealed partial class ModContext
{
    public event Action<RecipeTransition>? RecipeChanged;
    public event Action<ResourceChange>? ResourcesChanged;
    internal void Publish(RecipeTransition change)=>NotifyEach(RecipeChanged,change,"Recipe transition");
    internal void Publish(ResourceChange change)=>NotifyEach(ResourcesChanged,change,"Resource flow");

    internal static void ValidatePull(ItemPull request)
    {
        if(request.Destination.BlockId<=0 || request.Destination.Index<0 || request.Item==Guid.Empty ||
           request.Amount is <=0 or >1000000 || request.Timeout<TimeSpan.FromMilliseconds(200) ||
           request.Timeout>TimeSpan.FromMinutes(1))throw new ArgumentOutOfRangeException(nameof(request));
    }

    /// <summary>Keen selects the sources. A timeout or cancellation does not undo deliveries.</summary>
    public async Task<ItemPullResult> RequestItemsAsync(ItemPull request,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidatePull(request);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(WorldStopping,token);
        stop.Token.ThrowIfCancellationRequested();
        if(!RecipeCatalog.Items.TryGetValue(request.Item,out var item) ||
           !item.Divisible && decimal.Truncate(request.Amount)!=request.Amount)
            return new("InvalidItem",request.Amount);
        if(Session is not {LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer} ||
           !OwnershipAccess.CanEdit(request.Destination.BlockId) || Volatile.Read(ref FactoryAccess.Pull) is not {} pull)
            return new("Denied",request.Amount);
        return await pull(request,viewer,stop.Token).ConfigureAwait(false);
    }

    public async Task<ConveyorDiagnostic> DiagnoseConveyorAsync(InventoryKey source,InventoryKey destination,
        Guid item,CancellationToken token=default)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(WorldStopping,token);
        stop.Token.ThrowIfCancellationRequested();
        if(Session?.LocalPlayerId is not long viewer || Volatile.Read(ref FactoryAccess.Diagnose) is not {} read)
            return new("Unavailable",null);
        return await read(source,destination,item,viewer,stop.Token).ConfigureAwait(false);
    }
}

public sealed partial class Block
{
    /// <summary>Write only if the live thrust override still matches the caller's expectation.</summary>
    public async Task<bool> TrySetThrustOverrideAsync(float expected,float fraction,CancellationToken token=default)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        stop.Token.ThrowIfCancellationRequested();
        if(context.Session is not { HasServerAuthority:true,LocalOnly:true,LocalPlayerId:long viewer } ||
           Volatile.Read(ref FactoryAccess.Thrust) is not {} set)return false;
        if(!float.IsFinite(fraction) || fraction<0 || fraction>1)throw new ArgumentOutOfRangeException(nameof(fraction));
        return await set(Id,viewer,expected,fraction,stop.Token).ConfigureAwait(false);
    }

    public async Task<bool> TrySetCockpitOptionsAsync(CockpitOptions expected,CockpitOptions value,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(value);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        stop.Token.ThrowIfCancellationRequested();
        if(!CanEditProperties || context.Session?.LocalPlayerId is not long viewer ||
           Volatile.Read(ref FactoryAccess.Cockpit) is not {} set)return false;
        return await set(Id,viewer,expected,value,stop.Token).ConfigureAwait(false);
    }

    public async Task<bool> TryToggleAsync(CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        world.ThrowIfCancellationRequested();
        if(!CanEditProperties || context.GetDevice(Id)?.Enabled is not bool enabled)return false;
        return await TrySetEnabledAsync(enabled,!enabled,token).ConfigureAwait(false);
    }
}
