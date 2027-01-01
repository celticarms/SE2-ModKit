namespace SE2ML;

public sealed record FreightAddress(string Grid,GridCell Cell,Guid Definition);
public sealed record FreightStop(FreightAddress Port,FreightAddress Peer,FreightAddress From,int SourceIndex,
    FreightAddress To,int DestinationIndex,Guid Item,decimal Amount);
public sealed record FreightPlan(FreightStop[] Stops,int Next=0,bool CheckTransfer=false)
{
    public FreightAddress? Pilot {get;init;}
    public double CruiseSpeed {get;init;}=2;
    public int Priority {get;init;}=50;
    public FreightPlan Validate()
    {
        if(!(CruiseSpeed is >0 and <=5) || Priority is <0 or >100 || Stops==null || Stops.Length>32 || Next<0 || Next>Stops.Length || CheckTransfer && Next==Stops.Length)
            throw new ArgumentException("Invalid freight progress or more than 32 stops.");
        foreach(var stop in Stops)
        {
            if(stop==null || stop.Amount is <=0 or >1000000 || stop.Item==Guid.Empty ||
               stop.SourceIndex is <0 or >255 || stop.DestinationIndex is <0 or >255 ||
               new[]{stop.Port,stop.Peer,stop.From,stop.To}.Any(a=>a==null || string.IsNullOrWhiteSpace(a.Grid) || a.Definition==Guid.Empty) ||
               stop.Port.Grid!=stop.From.Grid || stop.Peer.Grid!=stop.To.Grid || stop.Port.Grid==stop.Peer.Grid)
                throw new ArgumentException("Invalid freight stop.");
        }
        return this;
    }
}

public sealed partial class ScriptStation
{
    private const string FreightKey="Freight.v1";
    public FreightPlan Freight
    {
        get{lock(gate){Program.DemandAccess();return settings.Read(FreightKey,new FreightPlan([])).Validate();}}
    }
    public void SetFreightPlan(FreightPlan plan)
    {
        lock(gate)
        {
            if(busy)throw new InvalidOperationException("Wait for the current run.");
            SaveFreight(plan);
        }
    }
    internal void SaveFreight(FreightPlan plan)
    {
        lock(gate){Program.DemandAccess();settings.Write(FreightKey,plan.Validate());}
    }
}

internal sealed partial class ScriptWorld
{
    internal long Locate(FreightAddress address)
    {
        var list=api.GetBlocks().Where(b=>b.GridName==address.Grid).ToArray();
        var found=list.Where(b=>b.DefinitionId==address.Definition && b.Properties?.Min==address.Cell).ToArray();
        if(found.Length!=1 || list.Any(b=>b.GridId!=found[0].GridId))
            throw new InvalidOperationException($"Load and uniquely name the saved grid {address.Grid}. Check block placement.");
        return found[0].Id;
    }

    internal FreightAddress Address(long id)
    {
        if(api.GetBlock(id) is not {GridName:{} name,Properties:{} p} block)throw new InvalidOperationException("Named grid required.");
        var result=new FreightAddress(name,p.Min,block.DefinitionId);
        if(Locate(result)!=id)throw new InvalidOperationException("Ambiguous address.");
        return result;
    }

    private Task FreightResume(CancellationToken ct)
    {
        var plan=LiveStation.Freight;
        priority=plan.Priority;
        return FreightRun(Locate(plan.Pilot??throw new InvalidOperationException("No saved pilot.")),plan.CruiseSpeed,ct);
    }

    internal async Task FreightRun(long cockpit,double speed,CancellationToken ct,FreightPlan? assignment=null,Action<FreightPlan>? persist=null)
    {
        Target(cockpit);
        if(!(speed is >0 and <=5) || api.GetShipController(cockpit)==null)throw new ArgumentException("Use a cockpit and speed up to 5 m/s.");
        var plan=(assignment??LiveStation.Freight).Validate();
        persist??=LiveStation.SaveFreight;
        if(plan.CheckTransfer)throw new InvalidOperationException("Inspect both inventories before FreightResolve.");
        if(plan.Next>=plan.Stops.Length)throw new InvalidOperationException("No remaining freight stops.");
        plan=plan with {Pilot=Address(cockpit),CruiseSpeed=speed,Priority=priority};
        persist(plan);
        while(plan.Next<plan.Stops.Length)
        {
            ct.ThrowIfCancellationRequested();
            var stop=plan.Stops[plan.Next];
            long port=Locate(stop.Port),peer=Locate(stop.Peer),source=Locate(stop.From),dest=Locate(stop.To);
            Target(port);Target(source);
            CheckReserve();
            if(api.GetConnectorPair(port) is {} pair && pair.RemoteBlock!=peer)
            {
                if(plan.Next==0 || Locate(plan.Stops[plan.Next-1].Peer)!=pair.RemoteBlock)
                    throw new InvalidOperationException("Unexpected departure dock.");
                previousStop=pair;
            }
            if(api.GetConnection(peer) is not {} dock || api.GetGridOwnership(dock.GridId) is not {CanBuild:true} owner ||
               owner.OwnerId!=api.Session?.LocalPlayerId || owner.OwnerId!=owner.ViewerId ||
               api.GetInventory(new(source,stop.SourceIndex))?.Items.Where(i=>i.Definition==stop.Item).Sum(i=>i.Amount) is not decimal stock ||
               stock<stop.Amount || api.GetInventory(new(dest,stop.DestinationIndex))==null)
                throw new InvalidOperationException("Check freight inventory, cargo and dock ownership.");
            if(api.DockGuidance(port,peer) is not {Range:<=5000})throw new InvalidOperationException("Destination unavailable or beyond 5 km.");
            await LeaveStop(cockpit,port,peer,ct,true);
            bool claimed=false;
            try
            {
                if(api.GetConnectorPair(port)==null)
                {
                    for(int leg=0;leg<64;leg++)
                    {
                        if(api.DockGuidance(port,peer) is not {} guide || guide.Range>5000 ||
                           api.GetBlockGeometry(peer) is not {} geometry || api.GetGrid(dock.GridId) is not {} remote)
                            throw new InvalidOperationException("Destination unavailable or beyond 5 km.");
                        if(guide.Range<=20)break;
                        var entry=Guidance.Add(Location(peer),FlightMath.Scale(Guidance.WorldAxis(remote,geometry.Forward),8));
                        var delta=DistanceVector.Sub(entry,Location(port));
                        var step=FlightMath.Scale(delta,Math.Min(1,speed*120/DistanceVector.Length(delta)));
                        await Flight(cockpit,Guidance.Add(Location(cockpit),step),speed,ct,cruise:true);
                    }
                    if(api.DockGuidance(port,peer) is not {Range:<=20})throw new InvalidOperationException("Transit limit. Resume to continue.");
                    await api.ReserveDockAsync(port,peer,priority,150,ct);
                    claimed=true;
                }
                await Deliver(cockpit,port,peer,new(source,stop.SourceIndex),new(dest,stop.DestinationIndex),
                    stop.Item,stop.Amount,ct,true,()=>persist(plan with {CheckTransfer=true}));
                plan=plan with {Next=plan.Next+1};
                persist(plan);
            }
            finally{if(claimed)api.ReleaseDock(port,peer);}
        }
    }
}
