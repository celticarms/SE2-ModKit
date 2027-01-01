namespace SE2ML;

internal sealed partial class GameplayWorld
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
