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
