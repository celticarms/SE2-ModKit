namespace SE2ML;

public sealed partial class ScriptStation
{
    private readonly HashSet<(long Block,int Index)> panels=[];
    internal async Task Display(long id,int index,string text,CancellationToken ct)
    {
        lock(gate)
        {
            ct.ThrowIfCancellationRequested();
            Program.DemandAccess();
            if(!panels.Contains((id,index)))
            {
                if(panels.Count>=8 || api.GetTextSurface(id,index) is not {ClaimedByThisMod:false} ||
                   !api.TryClaimTextSurface(id,index))throw new InvalidOperationException("LCD must be empty and unreserved.");
                panels.Add((id,index));
            }
            var snapshot=api.GetTextSurface(id,index);
            if(snapshot is not {ClaimedByThisMod:true,Pending:false} ||
               !api.TrySetTextSurface(snapshot,snapshot.Settings with {Text=text,ShowText=true}))
                throw new InvalidOperationException("LCD changed or no longer claimed.");
        }
        await ScriptWorld.WaitUntil(()=>api.GetTextSurface(id,index) is
            {ClaimedByThisMod:true,Pending:false,Settings.ShowText:true} live && live.Settings.Text==text,ct);
    }
}

internal sealed partial class ScriptWorld
{
    internal void ValidateSource(long id,ScriptEvent kind)
    {
        Target(id);
        var d=api.GetDevice(id);
        bool valid=kind switch
        {
            ScriptEvent.Timer=>d?.Timer!=null,
            ScriptEvent.Button=>d?.Kind==DeviceKind.ButtonPanel,
            ScriptEvent.Inventory=>api.GetInventories(id).Length>0,
            ScriptEvent.Production=>api.GetMachineRecipes(id)!=null,
            ScriptEvent.Sensor=>d?.Sensor!=null,
            ScriptEvent.Door=>d?.Door!=null,
            ScriptEvent.Connector=>api.GetConnection(id)?.Kind==ConnectionKind.Connector,
            ScriptEvent.Message=>id!=host.BlockId && api.CanProgramBlock(id),
            ScriptEvent.Power=>d!=null,
            _=>false
        };
        if(!valid)throw new InvalidOperationException("Incompatible event source.");
    }
    internal static async Task WaitUntil(Func<bool> ready,CancellationToken token)
    {
        long until=Environment.TickCount64+6000;
        while(!ready())
        {
            if(Environment.TickCount64>=until)throw new TimeoutException("Native state not confirmed within six seconds.");
            await Task.Delay(50,token).ConfigureAwait(false);
        }
    }
    private static readonly SemaphoreSlim doors=new(1,1);
    private DoorReading ReadDoor(long id)
    {
        Target(id);
        return api.GetDevice(id) is {Working:true,Door:{} door}?door:throw new InvalidOperationException("Door unavailable.");
    }
    private async Task Cycle(long inner,long outer,string side,CancellationToken ct)
    {
        if(!await doors.WaitAsync(0,ct))throw new InvalidOperationException("Another door cycle is active.");
        try
        {
            bool Closed(long id)=>ReadDoor(id) is {Motion:DoorMotion.Closed,OpenRatio:<=0.001f};
            async Task Send(long id,TerminalOperation operation)
            {
                Target(id);
                if(!await api.ApplyTerminalOperationAsync(id,operation,ct))throw new InvalidOperationException("Door action refused.");
            }
            foreach(long id in new[]{inner,outer})
                if(!Closed(id))await Send(id,TerminalOperation.CloseDoor);
            await WaitUntil(()=>Closed(inner) && Closed(outer),ct);
            if(side=="seal")return;
            var open=side=="inner"?inner:outer;
            var other=open==inner?outer:inner;
            await Send(open,TerminalOperation.OpenDoor);
            try
            {
                await WaitUntil(()=>Closed(other)?ReadDoor(open) is {Motion:DoorMotion.Open,OpenRatio:>=0.999f}:
                    throw new InvalidOperationException("Opposite door moved."),ct);
            }
            catch
            {
                if(host.Operational && api.GetBlock(open)?.GridId==grid && Allowed(open))
                    await api.ApplyTerminalOperationAsync(open,TerminalOperation.CloseDoor,host.Lifetime);
                throw;
            }
        }
        finally{doors.Release();}
    }
    private object ShipCall(string name,object[] args,long id,DeviceInfo? d,Func<Func<CancellationToken,Task>,object> defer)
    {
        double Number(int index)=>(double)args[index];
        string Option()=>((string)args[1]).ToLowerInvariant();
        InvalidOperationException Invalid()=>new($"Invalid {name} target or argument.");
        BatteryReading Battery()=>d?.Battery??throw Invalid();
        ConnectionInfo Link()=>api.GetConnection(id) is {Kind:ConnectionKind.Connector} link?link:throw Invalid();
        object Write(Func<CancellationToken,Task<bool>> apply)=>defer(async ct=>{
            ct.ThrowIfCancellationRequested();
            Target(id);
            if(!await apply(ct).ConfigureAwait(false))throw new InvalidOperationException($"{name} refused.");
        });
        switch(name)
        {
            case "Charge":return Battery().CapacityMWh>0?100d*Battery().CurrentMWh/Battery().CapacityMWh:throw Invalid();
            case "Stored":return (double)Battery().CurrentMWh;
            case "Capacity":return (double)Battery().CapacityMWh;
            case "Flow":return (double)Battery().FlowMW;
            case "BatteryMode":return Battery().ChargeMode?.ToString()??throw Invalid();
            case "SetMode":
                if(Battery().ChargeMode==null)throw Invalid();
                var mode=Option() switch {"auto"=>BatteryChargeMode.Auto,"recharge"=>BatteryChargeMode.Recharge,
                    "discharge"=>BatteryChargeMode.Discharge,_=>throw Invalid()};
                return Write(ct=>api.SetBatteryChargeModeAsync(id,mode,ct));
            case "LCD":
                if(station==null || Number(1) is <0 or >255 || Number(1)!=Math.Truncate(Number(1)) ||
                    api.GetTextSurface(id,(int)Number(1))==null)throw Invalid();
                return defer(ct=>{Target(id);return station.Display(id,(int)Number(1),(string)args[2],ct);});
            case "Remaining":return d?.Timer?.RemainingSeconds??throw Invalid();
            case "Running":return d?.Timer?.State is {} state?state==TimerState.Running:throw Invalid();
            case "Delay":
                if(d?.Timer==null || Number(1) is <0 or >86400)throw Invalid();
                return Write(ct=>api.SetTimerDelayAsync(id,TimeSpan.FromSeconds(Number(1)),ct));
            case "Timer":
                if(d?.Timer==null)throw Invalid();
                var action=Option() switch {"start"=>TerminalOperation.StartTimer,"stop"=>TerminalOperation.StopTimer,
                    "trigger"=>TerminalOperation.TriggerTimer,_=>throw Invalid()};
                return Write(ct=>api.ApplyTerminalOperationAsync(id,action,ct));
            case "DoorRatio":return (double)ReadDoor(id).OpenRatio;
            case "Airlock":
                if(Number(1) is <1 or >9007199254740991 || Math.Truncate(Number(1))!=Number(1) || id==(long)Number(1))throw Invalid();
                var side=((string)args[2]).ToLowerInvariant();
                if(side is not ("inner" or "outer" or "seal"))throw Invalid();
                ReadDoor(id);ReadDoor((long)Number(1));
                return defer(ct=>Cycle(id,(long)Number(1),side,ct));
            case "Docked":return Link().Attached;
            case "Ready":return Link().Ready;
            case "Dock":
                var connect=Option() switch {"connect"=>true,"disconnect"=>false,_=>throw Invalid()};
                var op=connect?ConnectionCommand.Connect:ConnectionCommand.Disconnect;
                var peer=connect?Link().ReadyBlockId:Link().OtherBlockId;
                if(peer==null || !Link().Accepts(op))throw Invalid();
                if(connect && api.GetDockReservation(peer.Value) is {} hold && hold.Port!=id)throw Invalid();
                return Write(async ct=>{
                    if(connect && api.GetDockReservation(peer.Value) is {} active && active.Port!=id)return false;
                    if(!await api.RequestTargetAsync(id,op,peer,ct))return false;
                    await WaitUntil(()=>Link().Attached==connect && (!connect || Link().OtherBlockId==peer),ct);
                    return true;
                });
            case "Parked":return d?.Controller?.Parked??throw Invalid();
            case "Dampeners":return d?.Controller?.Dampeners??throw Invalid();
            case "Mass":return (double)(d?.Controller?.TotalMass??throw Invalid());
            case "TargetGyro":return d?.CockpitOptions?.TargetBasedGyro??throw Invalid();
            case "StallWarning":return d?.CockpitOptions?.StallWarningEnabled??throw Invalid();
            case "Override":return (double)(d?.ThrustOverride??throw Invalid());
            case "Thrust":
                if(Number(1) is <0 or >1 || d?.ThrustOverride is not float expected)throw Invalid();
                return Write(ct=>Target(id).TrySetThrustOverrideAsync(expected,(float)Number(1),ct));
            case "Cockpit":
                if(d?.CockpitOptions is not {} options)throw Invalid();
                return Write(ct=>Target(id).TrySetCockpitOptionsAsync(options,new((bool)args[1],(bool)args[2]),ct));
            default:throw Invalid();
        }
    }
}
