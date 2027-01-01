namespace SE2ML;

internal static class FlightDeviceAccess
{
    internal static Func<ConnectorPair,long,long,long,double,CancellationToken,Task<bool>>? Pump;
    internal static Func<long,long,bool?,CancellationToken,Task<double>>? Execute;
}

public sealed partial class ModContext
{
    internal Task<double> FlightDevice(long id,bool? mine,CancellationToken ct)
    {
        if(Session?.LocalPlayerId is not long viewer || Volatile.Read(ref FlightDeviceAccess.Execute) is not {} apply)
            throw new InvalidOperationException("Native device unavailable.");
        return apply(id,viewer,mine,ct);
    }

    public Task<decimal> MineAsync(long drill,decimal kilograms,int seconds,CancellationToken token=default) =>
        MineMeasuredAsync(drill,kilograms,seconds,null,token);

    internal async Task<decimal> MineMeasuredAsync(long drill,decimal kilograms,int seconds,Func<decimal>? measured,CancellationToken token)
    {
        if(kilograms is <=0 or >1000000 || seconds is <1 or >120)throw new ArgumentOutOfRangeException();
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,token);
        var ct=linked.Token;
        var block=GetBlock(drill)??throw new InvalidOperationException("Unknown drill.");
        InventorySnapshot Read()
        {
            if(GetBlock(drill)?.GridId!=block.GridId || !BlockSystems.CanEdit(this,drill))
                throw new InvalidOperationException("Drill unavailable or edit permission required.");
            if(GetDevice(drill) is not {Kind:DeviceKind.Drill,Working:true})
                throw new InvalidOperationException("Use a powered drill.");
            if(GetGrid(block.GridId) is not ({IsStatic:true} or {Physics:{Speed:<.1}}))
                throw new InvalidOperationException("Stop the mining grid first.");
            if(GetInventory(new(drill,0)) is not {} bin)
                throw new InvalidOperationException("Drill inventory unavailable.");
            return bin;
        }
        var initial=Read();
        if(initial.MassLimit-initial.Mass<kilograms)throw new InvalidOperationException("Insufficient drill capacity.");
        decimal start=measured?.Invoke()??initial.Mass;
        if(await FlightDevice(drill,true,ct)!=1)throw new InvalidOperationException("Drill refused mining.");
        try
        {
            long end=Environment.TickCount64+seconds*1000L;
            while(true)
            {
                await Task.Delay(100,ct);
                var bin=Read();
                var gain=(measured?.Invoke()??bin.Mass)-start;
                if(gain>=kilograms)return gain;
                if(bin.Mass>=bin.MassLimit || Environment.TickCount64>=end)
                    throw new InvalidOperationException($"Mining stopped after collecting {gain} kg. Check reach and capacity.");
            }
        }
        finally
        {
            if(await FlightDevice(drill,false,CancellationToken.None)!=1)
                throw new InvalidOperationException("Check drill. Stop not confirmed.");
        }
    }
}
