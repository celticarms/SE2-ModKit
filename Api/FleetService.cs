namespace SE2ML;

public sealed record ReservePolicy(long TankId,double Threshold,double Speed)
{
    public bool ShouldReturn(double percent)
    {
        if(TankId<0 || !(Threshold is >0 and <=100) || !(Speed is >0 and <=2) || !(percent is >=0 and <=100))
            throw new ArgumentException("Use a 0–100 percent reading, positive reserve and speed up to 2 m/s.");
        return percent<=Threshold;
    }
}

internal sealed partial class ScriptWorld
{
    private sealed class Divert : Exception {}
    private ReservePolicy? reserve;
    private long homeCockpit;
    private ConnectorPair? previousStop;

    internal void CheckReserve()
    {
        if(reserve is not {} r)return;
        if(r.TankId!=0)Target(r.TankId);
        double level=r.TankId==0?api.ReadFlightEnergy(grid).Percent:
            api.ReadTankLevel(r.TankId)?.Percent??throw new InvalidOperationException("Fuel reading unavailable.");
        if(r.ShouldReturn(level))throw new Divert();
    }

    internal async Task Service(long port,long id,double target,int seconds,CancellationToken ct,long supply=0)
    {
        if(!(target is >0 and <=100))throw new ArgumentException("Use a service target above 0 and up to 100 percent.");
        Target(port);Target(id);
        var pair=api.GetConnectorPair(port)??throw new InvalidOperationException("Dock before servicing.");
        var device=api.GetDevice(id);
        var mode=device?.Battery?.ChargeMode;
        var stock=device?.Stockpile;
        if(device?.GasDischargeOnly==true)throw new InvalidOperationException("Set the gas tank to Auto before refueling.");
        if(mode==null && (stock==null || api.ReadTankLevel(id)==null))
            throw new InvalidOperationException("Select a battery or gas tank.");
        bool supplyAuto=false;
        if(supply!=0)
        {
            if(id==supply || api.ReadTankLevel(id) is not {} receiver ||
                api.ReadTankLevel(supply) is not {Liters:>0} source || receiver.Resource!=source.Resource ||
                api.GetDevice(supply) is not {Stockpile:false,GasDischargeOnly:bool discharge} ||
                api.GetBlock(supply) is not {} provider || provider.GridId!=grid && provider.GridId!=pair.RemoteGrid ||
                api.GetGridOwnership(provider.GridId) is not {CanBuild:true} owner ||
                owner.OwnerId!=api.Session?.LocalPlayerId || owner.OwnerId!=owner.ViewerId)
                throw new InvalidOperationException("Choose a distinct owned supply tank of the same gas on the ship or paired grid.");
            supplyAuto=!discharge;
        }
        async Task<bool> Full()
        {
            Target(port);Target(id);
            if(api.GetConnectorPair(port)!=pair)throw new InvalidOperationException("Service dock changed.");
            if(supply!=0 && pair.RemoteGrid==api.GetBlock(supply)?.GridId &&
               api.GetConnection(port)?.ConveyorConnected!=true)throw new InvalidOperationException("Service requires a live conveyor link.");
            var level=await api.FlightDevice(id,null,ct);
            if(level is >=0 and <=100)return level>=target;
            throw new InvalidOperationException("Service reading unavailable.");
        }
        if(await Full())return;
        if(supply!=0 && api.GetBlock(supply)?.GridId==pair.RemoteGrid)
        {
            var deadline=Environment.TickCount64+seconds*1000L;
            if(api.Session?.LocalPlayerId is not long me || Volatile.Read(ref FlightDeviceAccess.Pump) is not {} pump)
                throw new InvalidOperationException("Cross-grid gas service unavailable.");
            while(!await pump(pair,id,supply,me,target,ct))
            {
                if(Environment.TickCount64>=deadline)throw new TimeoutException("Gas service stopped short. Check tanks and dock.");
                await Task.Delay(50,ct);
                Target(port);Target(id);
                if(api.GetConnectorPair(port)!=pair)throw new InvalidOperationException("Dock changed.");
            }
            await WaitUntil(()=>api.ReadTankLevel(id)?.Percent>=target-.001,ct);
            return;
        }
        bool change=mode!=null?mode!=BatteryChargeMode.Recharge:stock!=true;
        Task<bool> Set(bool active,CancellationToken token)=>mode!=null?
            api.SetBatteryChargeModeAsync(id,active?BatteryChargeMode.Recharge:mode.Value,token):
            api.SetGasTankStockpileAsync(id,active,token);
        bool switched=false,opened=false;
        try
        {
            if(change)
            {
                switched=await Set(true,ct);
                if(!switched)throw new InvalidOperationException("Service mode refused.");
            }
            if(supplyAuto && !await Full())
            {
                opened=await api.SetGasTankDischargeAsync(supply,true,ct);
                if(!opened)throw new InvalidOperationException("Supply tank refused discharge.");
            }
            long end=Environment.TickCount64+seconds*1000L;
            while(!await Full())
            {
                if(Environment.TickCount64>=end)throw new TimeoutException("Service target unmet. Check station supply and plumbing.");
                await Task.Delay(mode==null?5:20,ct);
            }
        }
        finally
        {
            try
            {
                if(opened && !await api.SetGasTankDischargeAsync(supply,false,CancellationToken.None))
                    throw new InvalidOperationException("Supply tank restoration refused.");
            }
            finally
            {
                if(switched && !await Set(false,CancellationToken.None))
                    throw new InvalidOperationException("Check service mode. Restoration refused.");
            }
        }
    }

    private async Task LeaveStop(long cockpit,long port,long peer,CancellationToken ct,bool freight=false)
    {
        if(previousStop is not {} prior || prior.RemoteBlock==peer)return;
        if(prior.LocalBlock!=port || api.GetConnectorPair(port)!=prior ||
           api.GetGrid(grid) is not {Physics:{Speed:<.08}} ship ||
           api.GetDevice(cockpit) is not {Occupied:false,Controller:{Dampeners:true,CanControlShip:true}} ||
           api.GetBlockGeometry(port)?.Forward!=new GridCell(0,0,-1) ||
           api.DockGuidance(port,peer) is not {} ahead || ahead.Range>(freight?5000:20) ||
           api.GetConnection(peer) is not {Attached:false})
            throw new InvalidOperationException($"Cannot depart. Dock match {api.GetConnectorPair(port)==prior}, speed {api.GetGrid(grid)?.Physics?.Speed:F2}, range {api.DockGuidance(port,peer)?.Range:F1}, next port attached {api.GetConnection(peer)?.Attached}. Check cockpit and orientation.");
        await Depart(cockpit,port,prior,ship,ct);
    }

    internal async Task Depart(long cockpit,long port,ConnectorPair prior,GridInfo ship,CancellationToken ct)
    {
        CheckReserve();
        var retreat=FlightMath.Scale(ship.Backward,4);
        if(await api.PathBlocked(ship,retreat,prior.RemoteGrid,prior.RemoteBlock,ct))
            throw new InvalidOperationException("Departure lane blocked.");
        if(!await api.RequestTargetAsync(port,ConnectionCommand.Disconnect,prior.RemoteBlock,ct))
            throw new InvalidOperationException("Undocking refused.");
        await WaitUntil(()=>api.GetConnection(port) is {Attached:false},ct);
        await WaitUntil(()=>api.GetDevice(cockpit)?.Controller?.Parked==false,ct);
        await Flight(cockpit,Guidance.Add(Location(cockpit),retreat),.8,ct,departing:prior);
        previousStop=null;
    }
}
