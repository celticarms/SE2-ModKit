using SE2ML;
namespace FleetOps;

internal sealed partial class State(ModContext context)
{
    internal readonly ModContext owner = context;
    internal static readonly object JobGate=new();
}

internal sealed partial class Actions(ScriptCall input, State context) : ScriptActions(input)
{
    private readonly State state = context;
    internal object Invoke()
    {
        var name=Call.Name;
        var args=Call.Arguments;
        double N(int i)=>(double)args[i];
        string S(int i)=>(string)args[i];
        long Integer(int i,long min=0,long max=int.MaxValue)=>
            N(i)>=min && N(i)<=max && N(i)==Math.Truncate(N(i))?(long)N(i):throw new ArgumentException("Expected an integer in range.");
        long Id(int i)=>Integer(i,1,9007199254740991);
        object Defer(Func<CancellationToken,Task> action)=>Call.Defer(action);
        if(name=="DutyOff")return Defer(ct=>{state.SaveShuttle(Assignment() with {Duty=null,Stock=null});return Task.CompletedTask;});
        if(name=="ResumeShift")return Defer(ResumeShift);
        if(name=="ShuttleCycle")return Defer(ShuttleCycle);
        if(name=="ShuttleReturn")return Defer(ReturnShuttle);
        if(name=="ShuttleRun")return Defer(RunShuttle);
        long id=Id(0);
        Target(id);
        switch(name)
        {
            case "TravelSite":return Defer(ct=>TravelSite(id,N(1),ct));
            case "AutoRepair":return Defer(ct=>AutoRepair(id,(int)Integer(1,1,64),ct));
            case "ShiftLeft":return (double)(Assignment().Mission?.Remaining ?? 0);
            case "RepairSupply":return Defer(ct=>{SetRepairSupply(id,Id(1));return Task.CompletedTask;});
            case "FleetDuty":return Defer(ct=>{SetDuty(id,(int)Integer(1,5,3600));return Task.CompletedTask;});
            case "FleetStock":return Defer(ct=>{SetStock(id,Id(1),Definition(S(2),false),(decimal)N(3),(decimal)N(4));return Task.CompletedTask;});
            case "QueueShift":return Defer(ct=>StartShift(id,N(1),N(2),(decimal)N(3),(int)Integer(4,1,120),(int)Integer(5,1,128),ct,true));
            case "FleetShift":return Defer(ct=>FleetShift(id,N(1),N(2),(decimal)N(3),(int)Integer(4,1,120),(int)Integer(5,1,128),ct));
            case "MineShift":return Defer(ct=>StartShift(id,N(1),N(2),(decimal)N(3),(int)Integer(4,1,120),(int)Integer(5,1,128),ct));
            case "ShuttleRoute":return Defer(ct=>ShuttleRoute(id,N(1),(decimal)N(2),(int)Integer(3,1,120),(int)Integer(4,1,32),ct));
            case "ShuttleMine":return Defer(ct=>MineForShuttle(id,N(1),(decimal)N(2),(int)Integer(3,1,120),ct));
            case "ShuttleAssign":return Defer(ct=>{AssignShuttle(id,Id(1),Id(2),Id(3),Id(4),Definition(S(5),false),N(6));return Task.CompletedTask;});
            case "ShuttleCare":return Defer(ct=>{SetCare(id,Id(1),N(2),Id(3),Id(4));return Task.CompletedTask;});
            case "ShuttleStatus":return Assignment().Status;
            case "ShuttleResolve":case "ShuttleReset":return Defer(ct=>{
                var assigned=Assignment();
                if(name=="ShuttleReset"){
                    if(assigned.Status=="Review" || assigned.Status=="Service" || api.GetConnectorPair(Locate(assigned.Port))!=null)
                        throw new InvalidOperationException("Resolve the trip and undock first.");
                    state.SaveShuttle(assigned with {Trip=null,Serviced=false,Origin=null,Returning=false,Mission=null});
                }else{
                    if(assigned.Status!="Review")throw new InvalidOperationException("No transfer to review.");
                    state.SaveShuttle(assigned with {Trip=assigned.Trip! with {Next=(int)Integer(1,0,1),CheckTransfer=false}});
                }
                return Task.CompletedTask;
            });
            case "MineOrder":return Defer(ct=>{Target(id);state.SetMiningOrder(S(1),Definition(S(2),false),(decimal)N(3),(int)Integer(4,0,100));return Task.CompletedTask;});
            case "OreDue":return (double)(state.MiningOrders.SingleOrDefault(j=>j.Name==S(1))?.RemainingKg??-1);
            case "MineLoop":return Defer(ct=>MineCycles(id,Id(1),S(2),N(3),(decimal)N(4),(int)Integer(5,1,120),(int)Integer(6,1,32),0,0,ct));
            case "MineBuffered":case "MineFleet":return Defer(ct=>MineCycles(id,Id(1),null,N(2),(decimal)N(3),(int)Integer(4,1,120),(int)Integer(5,1,32),Id(6),Id(7),ct,name=="MineBuffered"?Id(8):0));
            case "FeedBuffer":return Defer(ct=>FeedOre(id,Id(1),Id(3),ct,Definition(S(2),false)));
            case "FeedOre":return Defer(ct=>FeedOre(id,Id(1),Id(2),ct));
            case "Excavate":return Defer(ct=>Excavate(id,Id(1),S(2),N(3),(decimal)N(4),(int)Integer(5,1,120),ct));
            default:throw new InvalidOperationException(name);
        }
    }
}
