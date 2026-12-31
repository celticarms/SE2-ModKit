namespace SE2ML;

public enum MachineFault { None, EmergencyStop, Overload, MechanicalFailure, PowerLoss, FluidLoss, DriveRefused, PositionError, SensorFailure, Yield, Fatigue, Wear, SensorTimeout, Obstruction }

/// <summary>One controller per assembly. Interlocks are sampled before, during and after motion.
/// Route all moves through this instance. A trip cancels its leases and requires an explicit reset.</summary>
public sealed partial class ProtectedMachine
{
    readonly AxisAssembly assembly;
    readonly Func<double> load;
    readonly Func<MachineFault>? inspect;
    readonly object gate=new();
    CancellationTokenSource? running;
    MachineFault fault;
    public double MaximumKg { get; }
    public MachineFault Fault { get {lock(gate)return fault;} }
    public bool Moving { get {lock(gate)return running!=null;} }

    public ProtectedMachine(AxisAssembly assembly,double maximumKg,Func<double> measuredKg,Func<MachineFault>? inspect=null)
    {
        if(!double.IsFinite(maximumKg)||maximumKg<=0)throw new ArgumentOutOfRangeException(nameof(maximumKg));
        this.assembly=assembly??throw new ArgumentNullException(nameof(assembly));
        load=measuredKg??throw new ArgumentNullException(nameof(measuredKg));
        MaximumKg=maximumKg;
        this.inspect=inspect;
    }

    MachineFault Check()
    {
        try{
            if(!assembly.Intact)return MachineFault.MechanicalFailure;
            double kg=load();
            if(!double.IsFinite(kg)||kg<0)return MachineFault.SensorFailure;
            if(kg>MaximumKg)return MachineFault.Overload;
            return inspect?.Invoke()??MachineFault.None;
        }catch(Exception){return MachineFault.SensorFailure;}
    }

    public void EmergencyStop()=>Trip(MachineFault.EmergencyStop);
    public void Trip(MachineFault reason)
    {
        if(reason==MachineFault.None)throw new ArgumentOutOfRangeException(nameof(reason));
        lock(gate){
            if(fault==MachineFault.None)fault=reason;
            running?.Cancel();
        }
    }

    public bool TryReset()
    {
        lock(gate){
            if(running!=null||Check()!=MachineFault.None)return false;
            fault=MachineFault.None;
            return true;
        }
    }

    bool Ready()
    {
        var reason=Check();
        if(reason!=MachineFault.None)Trip(reason);
        return Fault==MachineFault.None;
    }

    async Task<bool> Run(Func<CancellationToken,Task<bool>> motion,CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        lock(gate){
            if(running!=null||fault!=MachineFault.None)return false;
            running=stop;
        }
        try{
            stop.Token.ThrowIfCancellationRequested();
            if(!Ready())return false;
            bool ok=await motion(stop.Token).ConfigureAwait(false);
            if(!Ready())return false;
            if(!ok)Trip(MachineFault.DriveRefused);
            return ok && !stop.IsCancellationRequested;
        }catch(OperationCanceledException) when(stop.IsCancellationRequested && !token.IsCancellationRequested){return false;}
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch{Trip(MachineFault.DriveRefused);throw;}
        finally{lock(gate)running=null;}
    }

    public Task<bool> DriveAsync(IEnumerable<AxisDrive> commands,TimeSpan duration,CancellationToken token=default)=>
        Run(ct=>assembly.DriveAsync(commands,duration,Ready,ct),token);

    internal static double AngularError(HingeReading h,double radians)
    {
        if(!float.IsFinite(h.Angle) || !double.IsFinite(radians) ||
           h.Limited && !(h.Minimum<=radians && radians<=h.Maximum))return double.NaN;
        double error=radians-h.Angle;
        return h.Limited?error:Math.IEEERemainder(error,Math.Tau);
    }

    /// <summary>Absolute radians. Use shortest travel only on unrestricted rotors. Verify two settled readings.</summary>
    public Task<bool> PositionAsync(Block axis,double radians,double tolerance=.001,float maxSpeed=.5f,CancellationToken token=default)
    {
        if(!double.IsFinite(radians)||!(tolerance is >=.00001 and <=.1)||!(maxSpeed>0)||
            !assembly.Contains(axis)||!axis.AllowsSpeed(maxSpeed)||!axis.AllowsSpeed(-maxSpeed))
            throw new ArgumentException("Invalid axis, target, tolerance or speed.");
        return Run(async ct=>{
            int settled=0;
            for(int i=0;i<16;i++){
                ct.ThrowIfCancellationRequested();
                if(!Ready())return false;
                var h=axis.Context.GetConnection(axis.Id)?.Hinge;
                if(h==null || h.Locked || h.Velocity!=0)break;
                double error=AngularError(h,radians);
                if(!double.IsFinite(error))break;
                if(Math.Abs(error)<=tolerance){
                    if(++settled==2)return true;
                }else{
                    settled=0;
                    double seconds=Math.Clamp(Math.Abs(error)/maxSpeed,.25,1.5);
                    float rate=(float)Math.Clamp(error/seconds,-maxSpeed,maxSpeed);
                    if(!await assembly.DriveAsync([new(axis,rate)],TimeSpan.FromSeconds(seconds),Ready,ct).ConfigureAwait(false))
                        return false;
                }
                await Task.Delay(250,ct).ConfigureAwait(false);
            }
            Trip(MachineFault.PositionError);
            return false;
        },token);
    }
}
