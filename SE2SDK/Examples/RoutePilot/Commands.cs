using SE2ML;
namespace RoutePilot;

internal sealed partial class Actions(ScriptCall input) : ScriptActions(input)
{
    internal object Invoke()
    {
        var name=Call.Name;
        var args=Call.Arguments;
        double N(int i)=>(double)args[i];
        long Integer(int i,long min=0,long max=int.MaxValue)=>
            N(i)>=min && N(i)<=max && N(i)==Math.Truncate(N(i))?(long)N(i):throw new ArgumentException("Expected an integer in range.");
        long Id(int i)=>Integer(i,1,9007199254740991);
        object Defer(Func<CancellationToken,Task> action)=>Call.Defer(action);
        if(name=="RouteResume")return Defer(ct=>ResumeRoute(host.BlockId,ct));
        long id=Id(0);
        Target(id);
        var device=api.GetDevice(id);
        switch(name)
        {
            case "RouteCount":case "RouteNext":case "RouteAdd":case "RouteClear":case "RouteReset":case "RouteRun":
                if(device?.Controller==null || station==null)throw new InvalidOperationException("Use a cockpit and a live station.");
                if(name=="RouteCount")return (double)station.Route.Points.Length;
                if(name=="RouteNext")return (double)station.Route.Next;
                if(name=="RouteRun")return Defer(ct=>FollowRoute(id,ct));
                return Defer(ct=>{
                    Target(id);
                    ScriptRoute Append(ScriptRoute r)=>r with {Points=[..r.Points,new ScriptWaypoint(new(N(1),N(2),N(3)),N(4))]};
                    station.SaveRoute(name switch {
                        "RouteClear"=>new ScriptRoute([]),
                        "RouteReset"=>station.Route with {Next=0},
                        _=>Append(station.Route)
                    });
                    return Task.CompletedTask;
                });
            default:throw new InvalidOperationException(name);
        }
    }
}
