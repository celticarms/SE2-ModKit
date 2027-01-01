namespace SE2ML;

public sealed record FlightEnergy(double StoredMWh,double CapacityMWh)
{
    public double Percent=>CapacityMWh>0?100*StoredMWh/CapacityMWh:
        throw new InvalidOperationException("No battery capacity available.");
}

public sealed record TankLevel(Guid Resource,double Liters,double CapacityLiters)
{
    public double Percent=>CapacityLiters>0?100*Liters/CapacityLiters:
        throw new InvalidOperationException("Unknown tank capacity.");
}

public sealed partial class ModContext
{
    public FlightEnergy ReadFlightEnergy(long gridId)
    {
        double stored=0,capacity=0;
        foreach(var b in GetBlocks().Where(b=>b.GridId==gridId))
            if(GetDevice(b.Id) is {Functional:true,Battery:{CapacityMWh:>0} battery})
            {
                stored+=battery.CurrentMWh;
                capacity+=battery.CapacityMWh;
            }
        return new(stored,capacity);
    }

    public TankLevel? ReadTankLevel(long blockId)
    {
        if(GetBlock(blockId) is not {} block ||
           Specializations.GetValueOrDefault(block.DefinitionId) is not GasTankSpec {CapacityLiters:>0} tank ||
           GetDevice(blockId)?.FillRatio is not float ratio || !(ratio is >=0 and <=1))return null;
        return new(tank.ResourceId,ratio*(double)tank.CapacityLiters,tank.CapacityLiters);
    }
}

internal sealed partial class ScriptWorld
{
    internal async Task Deliver(long cockpit,long port,long peer,InventoryKey from,InventoryKey to,Guid item,
        decimal amount,CancellationToken ct,bool route=false,Action? beforeSend=null,bool dockedOnly=false)
    {
        if(amount is <=0 or >1000000)throw new ArgumentException("Invalid shipment quantity.");
        void Access()
        {
            Target(cockpit);Target(port);Target(from.BlockId);
            if(api.GetConnection(peer) is not {Kind:ConnectionKind.Connector} target || target.GridId==grid ||
                api.GetBlock(to.BlockId)?.GridId!=target.GridId ||
                api.Session?.LocalPlayerId is not long me ||
                api.GetGridOwnership(target.GridId) is not {CanBuild:true} owner ||
                owner.OwnerId!=me || owner.ViewerId!=me)
                throw new InvalidOperationException("Choose a receiving inventory on the owned destination grid.");
        }
        decimal CountItem(InventoryKey key)=>(api.GetInventory(key)??throw new InvalidOperationException("Inventory unavailable."))
            .Items.Where(i=>i.Definition==item).Sum(i=>i.Amount);
        Access();
        if(CountItem(from)<amount)throw new InvalidOperationException("Insufficient cargo.");
        _=CountItem(to);
        if(route)await LeaveStop(cockpit,port,peer,ct);
        if(!dockedOnly && api.GetConnectorPair(port)==null)
            await Flight(cockpit,default,.35,ct,port,peer,moving:true,automatic:true);
        Access();
        if(api.GetConnectorPair(port) is not {} pair || pair.RemoteBlock!=peer)
            throw new InvalidOperationException("Wrong dock. No cargo sent.");
        await WaitUntil(()=>api.GetConnection(port)?.ConveyorConnected==true,ct);
        Access();
        var before=CountItem(from);
        var received=CountItem(to);
        if(before<amount)throw new InvalidOperationException("Cargo changed during approach.");
        for(int attempt=0;;attempt++)
        {
            Access();
            if(api.GetConnectorPair(port)!=pair)throw new InvalidOperationException("Dock changed.");
            before=CountItem(from);
            received=CountItem(to);
            if(before<amount)throw new InvalidOperationException("Cargo changed during wait.");
            var preview=await api.RouteConnectorAsync(pair,from,to,item,amount,true,ct);
            if(new ConveyorPlan(preview.Requested,preview.Preview,preview.Steps).Allocated==amount)break;
            if(attempt>=20)throw new InvalidOperationException($"Delivery unavailable: {preview.Steps.FirstOrDefault()?.Status}");
            await Task.Delay(500,ct);
        }
        Access();
        beforeSend?.Invoke();
        var result=await api.RouteConnectorAsync(pair,from,to,item,amount,false,ct);
        if(result.Moved!=amount)throw new InvalidOperationException($"Sent {result.Moved}/{amount}. Check inventories before retrying.");
        try { await WaitUntil(()=>CountItem(from)==before-amount && CountItem(to)==received+amount,ct); }
        catch(TimeoutException){throw new InvalidOperationException("Transfer submitted. Check inventory changes before retrying.");}
        if(route)previousStop=pair;
    }
}
