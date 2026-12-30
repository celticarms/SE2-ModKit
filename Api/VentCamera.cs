namespace SE2ML;

/// <summary>Flow is in litres per second. Power is in MW.</summary>
public sealed record VentLimits(float CapacityPerSecond,float StandbyMW=0,float OperationalMW=0,float LowLevel=.01f);

/// <summary>Room state from the mod providing this vent. Oxygen is a fraction in [0,1].</summary>
public readonly record struct VentReading(bool Airtight,float Oxygen,bool Depressurize,bool Enabled=true);
public enum VentState { Depressurized,Depressurizing,Pressurized,Pressurizing }

/// <summary>Optional closed storage model for a mod-owned room. All quantities are litres.
/// Airtightness is an explicit input. No native inventory, room or suit gas is changed.</summary>
public sealed class VentRoom
{
    private readonly object sync=new();
    private double oxygen,reserve;
    private bool airtight;
    public double CapacityLiters { get; }
    public double ReserveCapacityLiters { get; }
    public double OxygenLiters { get { lock(sync) return oxygen; } }
    public double ReserveLiters { get { lock(sync) return reserve; } }
    public bool Airtight { get { lock(sync) return airtight; } set { lock(sync) airtight=value; } }

    public VentRoom(double capacityLiters,double reserveCapacityLiters,double oxygenLiters,double reserveLiters,bool airtight)
    {
        if(!double.IsFinite(capacityLiters) || capacityLiters<=0) throw new ArgumentOutOfRangeException(nameof(capacityLiters));
        if(!double.IsFinite(reserveCapacityLiters) || reserveCapacityLiters<=0) throw new ArgumentOutOfRangeException(nameof(reserveCapacityLiters));
        if(!(oxygenLiters>=0 && oxygenLiters<=capacityLiters)) throw new ArgumentOutOfRangeException(nameof(oxygenLiters));
        if(!(reserveLiters>=0 && reserveLiters<=reserveCapacityLiters)) throw new ArgumentOutOfRangeException(nameof(reserveLiters));
        (CapacityLiters,ReserveCapacityLiters,oxygen,reserve,this.airtight)=
            (capacityLiters,reserveCapacityLiters,oxygenLiters,reserveLiters,airtight);
    }

    internal VentReading Read(bool reverse)
    {
        lock(sync) return new(airtight,(float)(oxygen/CapacityLiters),reverse);
    }
    internal void Pump(double liters,bool reverse)
    {
        lock(sync)
        {
            if(!airtight || liters<=0) return;
            double change=reverse ? -Math.Min(liters,Math.Min(oxygen,ReserveCapacityLiters-reserve)) :
                Math.Min(liters,Math.Min(reserve,CapacityLiters-oxygen));
            oxygen+=change;
            reserve-=change;
        }
    }
}

/// <summary>Bridge to a room provider. A gas tank's fill fraction is never a room pressure.</summary>
public sealed class AirVent : BlockService
{
    private IDisposable? pump;
    private Func<VentReading>? sample;
    private Func<bool,bool>? change;
    private int changing;
    public VentLimits Limits { get; }
    internal AirVent(ModContext owner,long id,VentLimits limits,Func<VentReading> read,Func<bool,bool> set)
        : base(owner,id,DeviceKind.AirVent) => (Limits,sample,change)=(limits,read,set);

    public VentReading Reading
    {
        get
        {
            DemandAccess();
            var read=Volatile.Read(ref sample) ?? throw new ObjectDisposedException(nameof(AirVent));
            var state=read();
            if(state.Oxygen is not (>=0 and <=1)) throw new InvalidOperationException("Invalid room oxygen fraction.");
            return state;
        }
    }

    public bool IsRunning => Operational && Reading.Enabled;
    public bool Depressurize
    {
        get=>Reading.Depressurize;
        set
        {
            DemandAccess();
            if(Interlocked.Exchange(ref changing,1)!=0) throw new InvalidOperationException("Nested vent command.");
            try
            {
                if(Volatile.Read(ref change)?.Invoke(value)!=true)
                    throw new InvalidOperationException("Vent provider declined mode change.");
            }
            finally { Volatile.Write(ref changing,0); }
        }
    }
    internal void Connect(VentRoom room)
    {
        var previous=Owner.Session?.Elapsed;
        var subscription=Owner.OnClientFrame(frame=>
        {
            var now=frame.Session.Elapsed;
            var start=previous;
            previous=now;
            if(Operational && now is { } end && start is { } begin && end>begin &&
                Volatile.Read(ref sample) is { } read)
                room.Pump((end-begin).TotalSeconds*Limits.CapacityPerSecond,read().Depressurize);
        });
        Interlocked.Exchange(ref pump,subscription)?.Dispose();
        if(!Live) Interlocked.Exchange(ref pump,null)?.Dispose();
    }

    public VentState Status
    {
        get
        {
            var r=Reading;
            if(!Operational || !r.Enabled || !r.Airtight) return VentState.Depressurized;
            if(r.Depressurize) return r.Oxygen<=Limits.LowLevel ? VentState.Depressurized : VentState.Depressurizing;
            return r.Oxygen>=1-Limits.LowLevel ? VentState.Pressurized : VentState.Pressurizing;
        }
    }
    internal override void Release()
    {
        Interlocked.Exchange(ref pump,null)?.Dispose();
        Interlocked.Exchange(ref sample,null);
        Interlocked.Exchange(ref change,null);
    }
}

/// <summary>All fields of view in radians. Scan cone is in degrees. Use -1 for unlimited distance.</summary>
public sealed record CameraLimits(float MinFov,float MaxFov,float ConeDegrees=45,double DistanceMeters=10000,
    float MetersPerMillisecond=2,float IdleMW=0,float ChargingMW=0);

/// <summary>Opt-in camera on a terminal. The provider owns the view. SE2ML manages scan credit using world time.</summary>
public sealed class BlockCamera : BlockService
{
    private readonly object sync=new();
    private Func<bool>? active;
    private Func<float,bool>? changeFov;
    private TimeSpan? previous;
    private double credit;
    private bool enabled;
    private float fov;
    public CameraLimits Limits { get; }
    internal BlockCamera(ModContext owner,long id,CameraLimits limits,Func<bool>? view,Func<float,bool>? set)
        : base(owner,id,DeviceKind.CameraBlock) => (Limits,active,changeFov,fov)=(limits,view,set,limits.MaxFov);

    public bool IsActive => Operational && Volatile.Read(ref active)?.Invoke()==true;
    public float FieldOfView
    {
        get=>Volatile.Read(ref fov);
        set
        {
            DemandAccess();
            if(!float.IsFinite(value) || value<Limits.MinFov || value>Limits.MaxFov)
                throw new ArgumentOutOfRangeException(nameof(value));
            var setter=Volatile.Read(ref changeFov) ?? throw new NotSupportedException("No camera view provider.");
            if(!setter(value)) throw new InvalidOperationException("Camera provider declined the new field of view.");
            Volatile.Write(ref fov,value);
        }
    }
    public bool EnableRaycast
    {
        get { lock(sync) return Live && enabled; }
        set
        {
            DemandAccess();
            lock(sync)
            {
                Update();
                enabled=value;
            }
        }
    }

    private bool Update()
    {
        var now=Owner.Session?.Elapsed;
        var last=previous;
        previous=now;
        bool ready=enabled && Operational && now.HasValue;
        if(now<last) credit=0;
        if(ready && now>last)
        {
            credit+=(now.Value-last!.Value).TotalMilliseconds*Limits.MetersPerMillisecond;
            if(Limits.DistanceMeters>0) credit=Math.Min(credit,Limits.DistanceMeters);
        }
        return ready;
    }
    public double AvailableScanRange
    {
        get { lock(sync) return Update() ? credit : 0; }
    }
    private bool InRange(double distance) => double.IsFinite(distance) && distance>0 &&
        (Limits.DistanceMeters<0 || distance<=Limits.DistanceMeters);
    public bool CanScan(double distance) => InRange(distance) && AvailableScanRange>=distance;
    public int TimeUntilScan(double distance)
    {
        lock(sync)
        {
            if(!InRange(distance) || !Update()) return int.MaxValue;
            return (int)Math.Clamp(Math.Ceiling((distance-credit)/Limits.MetersPerMillisecond),0,int.MaxValue);
        }
    }
    public bool TrySpend(double distance)
    {
        lock(sync)
        {
            if(!InRange(distance) || !Update() || credit<distance) return false;
            credit-=distance;
            return true;
        }
    }
    internal override void Release()
    {
        Interlocked.Exchange(ref active,null);
        Interlocked.Exchange(ref changeFov,null);
    }
}

public sealed partial class ModContext
{
    public AirVent RegisterAirVent(long id,VentLimits limits,Func<VentReading> read,Func<bool,bool> setDepressurize)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(setDepressurize);
        ArgumentNullException.ThrowIfNull(limits);
        if(!float.IsFinite(limits.CapacityPerSecond) || limits.CapacityPerSecond<=0 ||
            limits.LowLevel is not (>=0 and <.5f) || !float.IsFinite(limits.OperationalMW) ||
            !(limits.StandbyMW>=0 && limits.StandbyMW<=limits.OperationalMW))
            throw new ArgumentOutOfRangeException(nameof(limits));
        return BlockSystems.Install(new AirVent(this,id,limits,read,setDepressurize));
    }
    /// <summary>Drive an isolated room and reserve with world elapsed time. One frame callback per vent.</summary>
    public AirVent RegisterAirVent(long id,VentLimits limits,VentRoom room)
    {
        ArgumentNullException.ThrowIfNull(room);
        bool reverse=false;
        var vent=RegisterAirVent(id,limits,()=>room.Read(Volatile.Read(ref reverse)),
            mode=>{ Volatile.Write(ref reverse,mode); return true; });
        try { vent.Connect(room); return vent; }
        catch { vent.Dispose(); throw; }
    }
    public AirVent? GetAirVent(long id) => JobStopping.IsCancellationRequested ? null : BlockSystems.Find(id) as AirVent;

    public BlockCamera RegisterBlockCamera(long id,CameraLimits limits,Func<bool>? isViewing=null,Func<float,bool>? setFov=null)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if(!(limits.MinFov>0 && limits.MaxFov>=limits.MinFov && limits.MaxFov<MathF.PI &&
            limits.ConeDegrees is >0 and <=90 && double.IsFinite(limits.DistanceMeters) &&
            (limits.DistanceMeters==-1 || limits.DistanceMeters>0) &&
            float.IsFinite(limits.MetersPerMillisecond) && limits.MetersPerMillisecond>0 &&
            float.IsFinite(limits.IdleMW) && limits.IdleMW>=0 &&
            float.IsFinite(limits.ChargingMW) && limits.ChargingMW>=0)) throw new ArgumentOutOfRangeException(nameof(limits));
        return BlockSystems.Install(new BlockCamera(this,id,limits,isViewing,setFov));
    }
    public BlockCamera? GetBlockCamera(long id) => JobStopping.IsCancellationRequested ? null : BlockSystems.Find(id) as BlockCamera;
}
