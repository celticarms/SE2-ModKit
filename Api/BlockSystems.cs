using System.Collections.Concurrent;

namespace SE2ML;

public enum WarheadCommand { Arm,Disarm,Start,Stop,SetTime,Detonate }
public sealed record WarheadReading(bool Armed,bool CountingDown,bool Powered,float Seconds,float? RemainingSeconds);

internal static class WarheadAccess
{
    internal static Func<long,long,WarheadCommand,float,CancellationToken,Task<bool>>? Request;
    internal static bool Allows(WarheadReading state,WarheadCommand action,float seconds) => action switch
    {
        WarheadCommand.Arm => state.Powered && !state.Armed,
        WarheadCommand.Disarm => state.Armed,
        WarheadCommand.Start => state.Armed && state.Powered && !state.CountingDown && state.Seconds>0,
        WarheadCommand.Stop => state.CountingDown,
        WarheadCommand.SetTime => float.IsFinite(seconds) && seconds is >0 and <=86400 &&
            (!state.CountingDown || state.Powered && state.Armed),
        WarheadCommand.Detonate => state.Armed && state.Powered,
        _ => false
    };
}

[Flags]
public enum ProgramTrigger { None=0,Terminal=1,Trigger=2,Mod=8,Script=16,Update1=32,Update10=64,Update100=128,Once=256,IGC=512 }
public enum JumpState { Charging,Ready,Jumping }
public sealed record JumpLimits(float CapacityMWh,float MinimumMeters,float MaximumMeters,
    float ChargingMW,double MaxMassKg,float Efficiency=1);
public sealed record JumpRequest(long BlockId,float Meters,bool UsePilot,bool SkipSound);

/// <summary>One mod-provided service on a live terminal. Registrations end on removal or owner shutdown.</summary>
public abstract class BlockService : IDisposable
{
    internal readonly ModContext Owner;
    internal readonly DeviceKind Kind;
    internal readonly CancellationToken Lifetime;
    public long BlockId { get; }
    private int disposed;
    private CancellationTokenRegistration cancel;
    internal BlockService(ModContext owner,long id,DeviceKind kind)
    {
        Owner=owner;
        Kind=kind;
        BlockId=id;
        Lifetime=owner.JobStopping;
    }

    internal bool Live => disposed==0 && !Lifetime.IsCancellationRequested;
    internal bool Allowed => Live && (this is BlockProgram ? Owner.CanProgramBlock(BlockId) : BlockSystems.CanEdit(Owner,BlockId));
    internal bool Operational => Allowed && DeviceAccess.Current.GetValueOrDefault(BlockId) is
        { Functional:true,Working:true,Enabled:not false };
    internal void DemandAccess()
    {
        if(!Allowed) throw new InvalidOperationException("Block service unavailable or edit permission denied.");
    }
    internal void Listen()
    {
        Owner.BlockRemoved+=Removed;
        cancel=Lifetime.Register(Dispose);
    }
    private void Removed(BlockInfo block) { if(block.Id==BlockId) Dispose(); }
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0) return;
        Owner.BlockRemoved-=Removed;
        cancel.Unregister();
        BlockSystems.Remove(this);
        Release();
    }
    internal abstract void Release();
}

/// <summary>An installed mod supplies the program. Input strings are data, never compiled by the loader.</summary>
public sealed class BlockProgram : BlockService
{
    private Action<BlockProgram,string,ProgramTrigger>? run;
    private int running;
    private string storage="",argument="";
    public string ProgramData { get; }
    public bool IsRunning => Volatile.Read(ref running)!=0;
    public string Storage { get=>storage; set { DemandAccess(); storage=value ?? ""; } }
    public string Argument { get=>argument; set { DemandAccess(); argument=value ?? ""; } }

    internal BlockProgram(ModContext owner,long id,string description,Action<BlockProgram,string,ProgramTrigger> action)
        : base(owner,id,DeviceKind.ProgrammableBlock) => (ProgramData,run)=(description,action);

    public bool TryRun(string? argument,ProgramTrigger source=ProgramTrigger.Mod)
    {
        if(!Operational || Interlocked.CompareExchange(ref running,1,0)!=0) return false;
        try
        {
            if(!Operational || Volatile.Read(ref run) is not { } action) return false;
            action(this,argument ?? Argument,source);
            return true;
        }
        catch(Exception ex) { Owner.Log($"Block program {BlockId} failed: {ex.Message}"); return false; }
        finally { Volatile.Write(ref running,0); }
    }
    internal Action? Released;
    internal override void Release()
    {
        Interlocked.Exchange(ref run,null);
        Interlocked.Exchange(ref Released,null)?.Invoke();
    }
}

/// <summary>Charge is in MWh. The providing mod supplies charge and performs the movement.
/// A declined or failed movement leaves the charge intact.</summary>
public sealed class JumpDrive : BlockService
{
    private Func<JumpRequest,bool>? move;
    private readonly object gate=new();
    private float charge,ratio=1;
    private bool jumping,recharge=true;
    public JumpLimits Limits { get; }
    public float StoredPower
    {
        get { lock(gate) return charge; }
        set
        {
            DemandAccess();
            if(!float.IsFinite(value) || value<0 || value>Limits.CapacityMWh) throw new ArgumentOutOfRangeException(nameof(value));
            lock(gate)
            {
                if(jumping) throw new InvalidOperationException("Jump in progress.");
                charge=value;
            }
        }
    }
    public bool Recharge { get { lock(gate) return recharge; } set { DemandAccess(); lock(gate) recharge=value; } }
    public float DistanceRatio
    {
        get { lock(gate) return ratio; }
        set
        {
            DemandAccess();
            if(!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            lock(gate) ratio=Math.Clamp(value,0,1);
        }
    }
    public float DistanceMeters => Limits.MinimumMeters+DistanceRatio*(Limits.MaximumMeters-Limits.MinimumMeters);
    public JumpState Status
    {
        get { lock(gate) return jumping ? JumpState.Jumping : charge>=Limits.CapacityMWh ? JumpState.Ready : JumpState.Charging; }
    }
    internal JumpDrive(ModContext owner,long id,JumpLimits limits,Func<JumpRequest,bool> movement)
        : base(owner,id,DeviceKind.JumpDrive) => (Limits,move)=(limits,movement);

    public bool TryJump(bool usePilot=true,bool skipSound=false)
    {
        JumpRequest request;
        lock(gate)
        {
            if(!Operational || jumping || charge<Limits.CapacityMWh) return false;
            if(Owner.GetBlock(BlockId) is not { } block) return false;
            var grid=Owner.GetGrid(block.GridId);
            if(grid?.IsStatic==true || grid?.Physics?.Mass is float mass && mass>Limits.MaxMassKg) return false;
            request=new(BlockId,DistanceMeters,usePilot,skipSound);
            jumping=true;
        }
        bool accepted=false;
        try { return accepted=Operational && Volatile.Read(ref move)?.Invoke(request)==true; }
        catch(Exception ex) { Owner.Log($"Jump request {BlockId} failed: {ex.Message}"); return false; }
        finally { lock(gate) { if(accepted) charge=0; jumping=false; } }
    }
    internal override void Release() => Interlocked.Exchange(ref move,null);
}

/// <summary>A mod-designated cryo seat. Occupancy comes from the real seat. No stasis or suit changes are implied.</summary>
public sealed class CryoChamber : BlockService
{
    internal CryoChamber(ModContext owner,long id,float idleMW) : base(owner,id,DeviceKind.CryoChamber)
        => IdlePowerMW=idleMW;
    public float IdlePowerMW { get; }
    private DeviceInfo? Seat => Allowed && DeviceAccess.Current.GetValueOrDefault(BlockId) is
        { Kind:DeviceKind.Cockpit } seat ? seat : null;
    public bool? Occupied=>Seat?.Occupied;
    public long? PilotIdentityId=>Seat is { Occupied:true } seat ? seat.PilotIdentityId : null;
    internal override void Release() { }
}

internal static class BlockSystems
{
    private static readonly ConcurrentDictionary<long,BlockService> active=new();
    private static long version;
    internal static long Version => Interlocked.Read(ref version);
    internal static bool CanEdit(ModContext owner,long id) =>
        !owner.JobStopping.IsCancellationRequested && owner.Session is { LocalOnly:true,IsServer:true,IsDedicated:false } &&
        OwnershipAccess.CanEdit(id);

    internal static T Install<T>(T service) where T:BlockService
    {
        service.DemandAccess();
        var device=DeviceAccess.Current.GetValueOrDefault(service.BlockId);
        if(service is CryoChamber)
        {
            if(device is not { Kind:DeviceKind.Cockpit,Occupied:not null })
                throw new InvalidOperationException("Select a native cockpit with a readable seat.");
        }
        else if(service is Searchlight)
        {
            if(device is not { Kind:DeviceKind.ReflectorLight,Light.Spec.Reflector:true })
                throw new InvalidOperationException("Select a native reflector.");
        }
        else if(device?.Kind is not (DeviceKind.Switch or DeviceKind.Terminal))
            throw new InvalidOperationException("Select an ordinary terminal without a specialized device.");
        if(!active.TryAdd(service.BlockId,service)) throw new InvalidOperationException("This block already has a provider.");
        service.Listen();
        Interlocked.Increment(ref version);
        service.Lifetime.ThrowIfCancellationRequested();
        return service;
    }

    internal static void Remove(BlockService service)
    {
        if(active.TryRemove(new KeyValuePair<long,BlockService>(service.BlockId,service))) Interlocked.Increment(ref version);
    }
    internal static BlockService? Find(long id) => active.TryGetValue(id,out var service) && service.Live ? service : null;
    internal static DeviceInfo? Describe(long id,DeviceInfo? device) =>
        device?.Kind is DeviceKind.Switch or DeviceKind.Terminal or DeviceKind.Cockpit or DeviceKind.ReflectorLight && Find(id) is { } provider &&
            (provider is CryoChamber)==(device.Kind==DeviceKind.Cockpit) &&
            (provider is Searchlight)==(device.Kind==DeviceKind.ReflectorLight) ? device with { Kind=provider.Kind } : device;
}

public sealed partial class ModContext
{
    public long BlockServiceVersion => BlockSystems.Version;

    /// <summary>Designate a real local cockpit as a cryo chamber until disposal or world exit.
    /// Optional idle power is descriptive only. Omit it to use the seat's base MW rating when available.</summary>
    public CryoChamber RegisterCryoChamber(long blockId,float? idleMW=null)
    {
        idleMW??=GetBlock(blockId) is { } block ?
            Specializations.GetValueOrDefault(block.DefinitionId)?.BasePowerInputMW ?? 0 : 0;
        if(!float.IsFinite(idleMW.Value) || idleMW<0) throw new ArgumentOutOfRangeException(nameof(idleMW));
        return BlockSystems.Install(new CryoChamber(this,blockId,idleMW.Value));
    }
    public CryoChamber? GetCryoChamber(long id) => JobStopping.IsCancellationRequested ? null : BlockSystems.Find(id) as CryoChamber;
    public BlockProgram RegisterProgrammableBlock(long blockId,string description,Action<BlockProgram,string,ProgramTrigger> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return BlockSystems.Install(new BlockProgram(this,blockId,description,action));
    }
    public BlockProgram? GetBlockProgram(long id) => JobStopping.IsCancellationRequested ? null : BlockSystems.Find(id) as BlockProgram;

    public JumpDrive RegisterJumpDrive(long blockId,JumpLimits limits,Func<JumpRequest,bool> movement)
    {
        ArgumentNullException.ThrowIfNull(movement);
        if(!(float.IsFinite(limits.CapacityMWh) && limits.CapacityMWh>0 && float.IsFinite(limits.MinimumMeters) &&
            limits.MinimumMeters>=0 && float.IsFinite(limits.MaximumMeters) && limits.MaximumMeters>limits.MinimumMeters &&
            float.IsFinite(limits.ChargingMW) && limits.ChargingMW>=0 && double.IsFinite(limits.MaxMassKg) &&
            limits.MaxMassKg>0 && limits.Efficiency is >0 and <=1)) throw new ArgumentOutOfRangeException(nameof(limits));
        return BlockSystems.Install(new JumpDrive(this,blockId,limits,movement));
    }
    public JumpDrive? GetJumpDrive(long id) => JobStopping.IsCancellationRequested ? null : BlockSystems.Find(id) as JumpDrive;

    /// <summary>Use this asynchronous form when the server's acceptance matters. All commands recheck permissions in the scene.</summary>
    public async Task<bool> ControlWarheadAsync(long id,WarheadCommand command,float seconds=0,CancellationToken cancellationToken=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancellationToken);
        linked.Token.ThrowIfCancellationRequested();
        if(!BlockSystems.CanEdit(this,id) || Session?.LocalPlayerId is not long viewer ||
            GetDevice(id)?.Warhead is not { } state || !WarheadAccess.Allows(state,command,seconds) ||
            Volatile.Read(ref WarheadAccess.Request) is not { } handler) return false;
        return await handler(id,viewer,command,seconds,linked.Token).ConfigureAwait(false);
    }
}
