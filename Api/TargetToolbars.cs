using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Native grid lock. The target may be present but outside the local entity index.</summary>
public sealed record GridTargetLock(bool Locked,long? TargetEntityId,float? DetectionRangeMeters);
public sealed partial record GridInfo
{
    public GridTargetLock? TargetLock { get; init; }
}

/// <summary>Native controller assignment change. Slot is local to one page of one toolbar.
/// SerializedSlot interleaves paired controller branches.</summary>
public readonly record struct ControllerSlotChange(long BlockId,int Toolbar,int Page,int Slot,int SerializedSlot);

public enum ToolbarActionKind { Unknown,Button,Toggle,Set }
/// <summary>Non-empty controller slot. Native property/method names are preserved, not executable code.</summary>
public sealed record ControllerSlot(int Toolbar,int Page,int Index,ToolbarActionKind Kind,string Action,
    long? BlockId,string? Group,TypeCode ParameterType=TypeCode.Empty,string? Parameter=null,bool Valid=true)
{
    // A flattened, stable index for APIs that do not distinguish toolbar branches and pages.
    public int SerializedIndex { get; init; }=Index;
    public Guid? GroupId { get; init; }
}
public sealed partial record DeviceInfo
{
    public ImmutableArray<ControllerSlot> ControllerSlots { get; init; }=[];
}

internal static class ControllerSlotAccess
{
    internal static Func<long,long,ControllerSlot,CancellationToken,Task<bool>>? Trigger;
}
internal static class GridTargetAccess
{
    internal static Func<long,long,CancellationToken,Task<bool>>? Request;
}

/// <summary>Optional action table owned by a registered combat or custom turret controller.</summary>
public abstract class ToolbarController : BlockService
{
    private sealed record Binding(ImmutableArray<ControllerSlot> Slots,Func<ControllerSlot,bool> Callback);
    private Binding? binding;
    private int dispatching;
    internal ToolbarController(ModContext owner,long id,DeviceKind kind) : base(owner,id,kind) { }
    internal ImmutableArray<ControllerSlot> Slots => Live ? Volatile.Read(ref binding)?.Slots ?? [] : [];

    internal void Configure(IEnumerable<ControllerSlot> actions,Func<ControllerSlot,bool> handler)
    {
        DemandAccess();
        var slots=actions.Take(257).ToImmutableArray();
        if(slots.Length>256 || slots.Any(s=>s==null || s.Toolbar<0 || s.Page<0 || s.Index<0 ||
            s.SerializedIndex<0 || string.IsNullOrWhiteSpace(s.Action) || !s.Valid ||
            (s.BlockId is >0)==!string.IsNullOrEmpty(s.Group)) ||
            slots.DistinctBy(s=>(s.Toolbar,s.Page,s.Index)).Count()!=slots.Length ||
            slots.DistinctBy(s=>s.SerializedIndex).Count()!=slots.Length)
            throw new ArgumentException("Provide up to 256 unique slots targeting one block or group each.",nameof(actions));
        Volatile.Write(ref binding,new(slots,handler));
        if(!Live) Volatile.Write(ref binding,null);
    }
    internal bool InvokeSlot(ControllerSlot slot)
    {
        if(!Operational || Volatile.Read(ref binding) is not { } table || !table.Slots.Contains(slot) ||
            Interlocked.Exchange(ref dispatching,1)!=0) return false;
        try { return ReferenceEquals(table,Volatile.Read(ref binding)) && Operational && table.Callback(slot); }
        finally { Volatile.Write(ref dispatching,0); }
    }
    internal override void Release()=>Volatile.Write(ref binding,null);
}

public sealed partial class ModContext
{
    public event Action<ControllerSlotChange>? ControllerSlotChanged;
    internal void Publish(ControllerSlotChange change)
    {
        if(!JobStopping.IsCancellationRequested && change.Page>=0 && change.Slot>=0 && change.Toolbar>=0 &&
            change.SerializedSlot>=0 && GetBlock(change.BlockId)!=null)
            NotifyEach(ControllerSlotChanged,change,"Toolbar assignment");
    }
    /// <summary>Supply detached toolbar metadata and an activation handler for your own registered controller.</summary>
    public void ConfigureControllerToolbar(long id,IEnumerable<ControllerSlot> slots,Func<ControllerSlot,bool> activate)
    {
        ArgumentNullException.ThrowIfNull(slots);
        ArgumentNullException.ThrowIfNull(activate);
        if(BlockSystems.Find(id) is not ToolbarController controller || controller.Owner!=this)
            throw new InvalidOperationException("Only the controller provider can configure its toolbar.");
        controller.Configure(slots,activate);
    }

    public ImmutableArray<ControllerSlot> GetControllerSlots(long id)
    {
        if(JobStopping.IsCancellationRequested) return [];
        return BlockSystems.Find(id) is ToolbarController controller ? controller.Slots : GetDevice(id)?.ControllerSlots ?? [];
    }

    /// <summary>Request the supplied current slot. Replaced or unavailable slots are rejected.</summary>
    public async Task<bool> ActivateControllerSlotAsync(long id,ControllerSlot slot,CancellationToken cancel=default)
    {
        ArgumentNullException.ThrowIfNull(slot);
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancel);
        linked.Token.ThrowIfCancellationRequested();
        if(!slot.Valid || !BlockSystems.CanEdit(this,id) || Session?.LocalPlayerId is not long player ||
            GetDevice(id) is not { Working:true } || !GetControllerSlots(id).Contains(slot)) return false;
        if(BlockSystems.Find(id) is ToolbarController controller) return controller.InvokeSlot(slot);
        var activate=Volatile.Read(ref ControllerSlotAccess.Trigger);
        return activate!=null && await activate(id,player,slot,linked.Token).ConfigureAwait(false);
    }

    /// <summary>Ask the active local SE2 cockpit to target at the reticle. Read the grid's next TargetLock sample for the outcome.</summary>
    public async Task<bool> TryTargetAtReticleAsync(CancellationToken cancel=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancel);
        linked.Token.ThrowIfCancellationRequested();
        if(Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long player,
            Character:{ SeatBlockId:long seat,Motion:CharacterMotion.Sitting } } ||
            GetDevice(seat) is not { Kind:DeviceKind.Cockpit,Working:true,Occupied:true,PilotIdentityId:long pilot } ||
            pilot!=player || Volatile.Read(ref GridTargetAccess.Request) is not { } request) return false;
        return await request(seat,player,linked.Token).ConfigureAwait(false);
    }
}
