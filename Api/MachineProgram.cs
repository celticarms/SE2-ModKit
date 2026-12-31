namespace SE2ML;

/// <summary>Bind a role to a live joint. Units are metres or radians, speeds per second.</summary>
public sealed record MachineAxis(string Name, Block Joint, float MaxSpeed, double Tolerance=.005)
{
    public AxisTarget At(double position)=>new(this,position);

    internal static double LinearError(PistonReading p,double target)=>
        double.IsFinite(target) && float.IsFinite(p.Position) && float.IsFinite(p.MinLimit) &&
        float.IsFinite(p.MaxLimit) && target>=p.MinLimit && target<=p.MaxLimit
            ? target-p.Position : double.NaN;

    internal double Error(double target)
    {
        var api=Joint.Context;
        if(api.GetConnection(Joint.Id) is not {Attached:true} link)return double.NaN;
        return link.Kind switch {
            ConnectionKind.Piston when api.GetDevice(Joint.Id)?.Piston is {Velocity:0} p=>LinearError(p,target),
            ConnectionKind.Hinge when link.Hinge is {Locked:false,Velocity:0} h=>ProtectedMachine.AngularError(h,target),
            _=>double.NaN
        };
    }
}

public readonly record struct AxisTarget(MachineAxis Axis,double Position);
public sealed record MachineResult(bool Completed,string Step,MachineFault Fault);

/// <summary>Build once on one thread. Each execution takes a snapshot of up to 128 named steps.</summary>
public sealed class MachineProgram
{
    internal sealed record Step(string Name,AxisTarget[] Targets,Func<bool>? Sensor,TimeSpan Timeout,
        MachineSensor? Condition=null,Func<IEnumerable<CollisionBeam>>? Clearance=null);
    readonly List<Step> steps=[];
    internal Step[] Snapshot()=>steps.Count>0?steps.ToArray():throw new InvalidOperationException("Empty program.");

    MachineProgram Add(Step step)
    {
        if(string.IsNullOrWhiteSpace(step.Name)||steps.Count>=128||steps.Any(s=>s.Name==step.Name))
            throw new ArgumentException("Use distinct step names and at most 128 steps.");
        steps.Add(step);
        return this;
    }

    /// <summary>Move to absolute positions with a common planned arrival time and feedback corrections.</summary>
    public MachineProgram Move(string name,params AxisTarget[] targets)
    {
        if(targets is not {Length:>=1 and <=16} || targets.Any(t=>t.Axis?.Joint==null ||
            string.IsNullOrWhiteSpace(t.Axis.Name) || !double.IsFinite(t.Position) ||
            !float.IsFinite(t.Axis.MaxSpeed) || t.Axis.MaxSpeed<=0 || !(t.Axis.Tolerance is >=.00001 and <=.1)) ||
            targets.DistinctBy(t=>t.Axis.Joint.Id).Count()!=targets.Length ||
            targets.DistinctBy(t=>t.Axis.Name).Count()!=targets.Length)
            throw new ArgumentException("Invalid or duplicate axis target.");
        return Add(new(name,targets.ToArray(),null,default));
    }

    /// <summary>Evaluate once on entry. A false reading skips the whole move.</summary>
    public MachineProgram MoveIf(string name,MachineSensor condition,params AxisTarget[] targets)
    {
        ArgumentNullException.ThrowIfNull(condition);
        Move(name,targets);
        steps[^1]=steps[^1] with {Condition=condition};
        return this;
    }

    /// <summary>Sample native physics at this step. Any hit latches Obstruction.</summary>
    public MachineProgram RequireClear(string name,Func<IEnumerable<CollisionBeam>> beams)
    {
        ArgumentNullException.ThrowIfNull(beams);
        return Add(new(name,[],null,default,Clearance:beams));
    }

    /// <summary>Poll a synchronous read-only sensor with the controller interlocks active.</summary>
    public MachineProgram WaitFor(string name,Func<bool> sensor,TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(sensor);
        if(timeout<=TimeSpan.Zero||timeout>TimeSpan.FromMinutes(5))throw new ArgumentOutOfRangeException(nameof(timeout));
        return Add(new(name,[],sensor,timeout));
    }
}

public sealed partial class ProtectedMachine
{
    /// <summary>Reserve this controller for the full sequence. Reset a latched fault before retrying.</summary>
    public async Task<MachineResult> ExecuteAsync(MachineProgram program,CancellationToken token=default)
    {
        var steps=program.Snapshot();
        var targets=steps.SelectMany(s=>s.Targets).ToArray();
        if(targets.Length==0 || targets.Any(t=>!assembly.Contains(t.Axis.Joint) ||
            !t.Axis.Joint.AllowsSpeed(t.Axis.MaxSpeed)||!t.Axis.Joint.AllowsSpeed(-t.Axis.MaxSpeed)) ||
            targets.GroupBy(t=>t.Axis.Name).Any(g=>g.Select(t=>t.Axis.Joint.Id).Distinct().Count()>1))
            throw new ArgumentException("Bind each name to one assembly member with supported speeds.");
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token,targets[0].Axis.Joint.Context.WorldStopping);
        string current="preflight";
        bool ok=await Run(async ct=>{
            // Reject unreachable targets before any earlier step can move.
            foreach(var step in steps)
                foreach(var t in step.Targets)
                    if(!double.IsFinite(t.Axis.Error(t.Position))){
                        current=step.Name;
                        Trip(MachineFault.PositionError);
                        return false;
                    }
            foreach(var step in steps){
                current=step.Name;
                ct.ThrowIfCancellationRequested();
                if(!Ready())return false;
                if(step.Condition is {} condition){
                    try{if(!condition.Read())continue;}
                    catch(Exception){Trip(MachineFault.SensorFailure);return false;}
                }
                if(step.Clearance is {} beams){
                    try{
                        var api=targets[0].Axis.Joint.Context;
                        if(await api.DetectCollisionAsync(beams(),ct).ConfigureAwait(false)!=null){
                            Trip(MachineFault.Obstruction);
                            return false;
                        }
                    }catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
                    catch(Exception){Trip(MachineFault.SensorFailure);return false;}
                }else if(step.Sensor is {} sensor){
                    long start=Environment.TickCount64;
                    while(true){
                        if(Environment.TickCount64-start>=step.Timeout.TotalMilliseconds){
                            Trip(MachineFault.SensorTimeout);
                            return false;
                        }
                        try{if(sensor())break;}
                        catch(Exception){Trip(MachineFault.SensorFailure);return false;}
                        await Task.Delay(50,ct).ConfigureAwait(false);
                        if(!Ready())return false;
                    }
                }else if(!await Seek(step.Targets,ct).ConfigureAwait(false))return false;
            }
            return true;
        },lifetime.Token).ConfigureAwait(false);
        return new(ok,current,Fault);
    }

    async Task<bool> Seek(AxisTarget[] targets,CancellationToken ct)
    {
        int settled=0;
        for(int pass=0;pass<32;pass++){
            ct.ThrowIfCancellationRequested();
            if(!Ready())return false;
            var samples=targets.Select(t=>(t.Axis,Error:t.Axis.Error(t.Position))).ToArray();
            if(samples.Any(s=>!double.IsFinite(s.Error)))break;
            var pending=samples.Where(s=>Math.Abs(s.Error)>s.Axis.Tolerance).ToArray();
            if(pending.Length==0){
                if(++settled>=2)return true;
            }else{
                settled=0;
                double seconds=Math.Max(.25,pending.Max(s=>Math.Abs(s.Error)/s.Axis.MaxSpeed));
                var moves=pending.Select(s=>new AxisDrive(s.Axis.Joint,(float)(s.Error/seconds)));
                if(!await assembly.DriveAsync(moves,TimeSpan.FromSeconds(Math.Min(2,seconds)),Ready,ct)
                    .ConfigureAwait(false))return false;
            }
            await Task.Delay(250,ct).ConfigureAwait(false);
        }
        Trip(MachineFault.PositionError);
        return false;
    }
}
