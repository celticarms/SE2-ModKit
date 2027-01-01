namespace SE2ML;

public sealed record FlightBase(WorldPoint Position,double Clearance)
{
    internal FlightBase Validate()
    {
        if(!double.IsFinite(DistanceVector.Length(Position)) ||
           !(Clearance==0 || Clearance is >=2 and <=60))
            throw new ArgumentException("Use zero for space or 2–60 m of surface clearance.");
        return this;
    }
}

public sealed partial class ScriptStation
{
    private const string HomeKey="FlightBase.v1";
    public FlightBase? Home
    {
        get { lock(gate){Program.DemandAccess();return settings.Read<FlightBase?>(HomeKey,null)?.Validate();} }
    }
    public void SetHome(FlightBase home)
    {
        lock(gate)
        {
            if(busy)throw new InvalidOperationException("Wait for the active run.");
            SaveHome(home);
        }
    }
    internal void SaveHome(FlightBase home)
    {
        lock(gate){Program.DemandAccess();settings.Write(HomeKey,home.Validate());}
    }
}

internal static partial class Guidance
{
    internal static WorldPoint WorldAxis(GridInfo g,GridCell v)=>Add(FlightMath.Scale(g.Right,v.X),
        Add(FlightMath.Scale(g.Up,v.Y),FlightMath.Scale(g.Backward,v.Z)));

    internal static WorldPoint Approach(WorldPoint delta,WorldPoint outward,double separation)
    {
        var depth=-DistanceVector.Dot(delta,outward);
        if(depth<.95)throw new InvalidOperationException("Approach from the front of the target connector.");
        var lateral=Add(delta,FlightMath.Scale(outward,depth));
        // Remove lateral error before crossing the final approach corridor.
        double standOff=DistanceVector.Length(lateral)>.1?Math.Min(3,depth):separation;
        return Add(delta,FlightMath.Scale(outward,standOff));
    }
}

internal sealed partial class ScriptWorld
{
    private ScriptStation LiveStation=>station??throw new InvalidOperationException("Use a live script terminal.");

    private Task ReturnHome(long cockpit,double speed,CancellationToken ct)
    {
        Target(cockpit);
        var home=LiveStation.Home??throw new InvalidOperationException("Set a home position first.");
        return home.Clearance==0?Flight(cockpit,home.Position,speed,ct):
            SurfaceFlight(cockpit,home.Position,home.Clearance,speed,false,ct);
    }

    private ConnectionInfo Gear(long id)
    {
        Check();
        if(api.GetConnection(id) is not {Kind:ConnectionKind.LandingGear} gear || gear.GridId!=grid)
            throw new InvalidOperationException("Use a landing gear or magnetic plate on this grid.");
        return gear;
    }

    private async Task SetGear(long id,bool locked,CancellationToken ct)
    {
        var gear=Gear(id);
        if(!locked && gear.AutoLock==true)
        {
            if(!await api.RequestConnectionAsync(id,ConnectionCommand.DisableAutoLock,ct))
                throw new InvalidOperationException("Cannot disable auto-lock.");
            await WaitUntil(()=>Gear(id).AutoLock==false,ct);
        }
        if(Gear(id).Attached==locked)return;
        if(locked)await WaitUntil(()=>Gear(id) is {Ready:true} or {Attached:true},ct);
        var state=Gear(id);
        var expected=locked?state.ReadyGridId:state.OtherGridId;
        if(state.Attached!=locked &&
            !await api.RequestTargetAsync(id,locked?ConnectionCommand.Lock:ConnectionCommand.Unlock,expected,ct))
            throw new InvalidOperationException("Gear request refused.");
        await WaitUntil(()=>Gear(id).Attached==locked,ct);
        if(locked && expected.HasValue && Gear(id).OtherGridId!=expected)
            throw new InvalidOperationException("Unexpected landing surface.");
    }

    private async Task LandLock(long cockpit,long gear,WorldPoint position,CancellationToken ct)
    {
        if(Gear(gear).Attached)throw new InvalidOperationException("Gear already locked.");
        await SurfaceFlight(cockpit,position,3,.6,true,ct);
        await SetGear(gear,true,ct);
    }
}
