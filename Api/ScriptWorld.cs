namespace SE2ML;

// The loader supplies the implementation. Mods reference only the API assembly.
internal abstract class ScriptWorld
{
    internal static Func<ModContext,BlockProgram,long,bool,ScriptStation?,ScriptWorld>? Factory;
    internal static ScriptWorld Create(ModContext api,BlockProgram program,long grid,bool writes,ScriptStation? station=null) =>
        (Factory ?? throw new InvalidOperationException("No script runtime loaded."))(api,program,grid,writes,station);
    internal abstract ModContext Context {get;}
    internal abstract BlockProgram Program {get;}
    internal abstract long GridId {get;}
    internal abstract ScriptStation? Station {get;}
    internal abstract int Priority {get;set;}
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<long,byte> flying=new();
    internal abstract Task Prospect(long drill, double radius, CancellationToken ct);
    internal abstract void CheckReserve();
    internal abstract Task Service(long port,long id,double target,int seconds,CancellationToken ct,long supply=0);
    internal abstract Task Depart(long cockpit,long port,ConnectorPair prior,GridInfo ship,CancellationToken ct);
    internal abstract Task Deliver(long cockpit,long port,long peer,InventoryKey from,InventoryKey to,Guid item,
        decimal amount,CancellationToken ct,bool route=false,Action? beforeSend=null,bool dockedOnly=false);
    internal abstract long Locate(FreightAddress address);
    internal abstract FreightAddress Address(long id);
    internal abstract Task FreightRun(long cockpit,double speed,CancellationToken ct,FreightPlan? assignment=null,Action<FreightPlan>? persist=null);
    internal abstract Task Survey(long block, double range, CancellationToken ct);
    internal abstract WorldPoint Location(long id);
    internal abstract Task Flight(long cockpit,WorldPoint goal,double speed,CancellationToken token,
        long port=0,long peer=0,WorldPoint turn=default,bool brake=false,FlightAttitude? align=null,long track=0,int seconds=0,bool combined=false,bool moving=false,bool surface=false,bool automatic=false,ConnectorPair? departing=null,bool cruise=false);
    internal abstract void ValidateSource(long id,ScriptEvent kind);
    internal abstract void Check();
    internal abstract Block Target(long id);
    internal abstract Guid Definition(string key,bool recipe);
    internal abstract object Invoke(string name,object[] args,int line,int column,ScriptSignature? expected=null);
    internal abstract Task ApplyAsync(CancellationToken token);
    internal static async Task WaitUntil(Func<bool> ready,CancellationToken token)
    {
        long until=Environment.TickCount64+6000;
        while(!ready())
        {
            if(Environment.TickCount64>=until)throw new TimeoutException("Native state not confirmed within six seconds.");
            await Task.Delay(50,token).ConfigureAwait(false);
        }
    }
}
