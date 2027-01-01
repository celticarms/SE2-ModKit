using SE2ML;
namespace FreightOps;

internal sealed partial class State(ModContext context)
{
    internal readonly ModContext owner = context;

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
        int Index(int i)=>(int)Integer(i,0,255);
        object Defer(Func<CancellationToken,Task> action)=>Call.Defer(action);
        if(name=="DispatchResume")return Defer(ct=>Dispatch(0,0,default,0,true,ct));
        long id=Id(0);
        Target(id);
        switch(name)
        {
            case "PostJob":return Defer(ct=>{
                Target(id);PostJob(S(1),Id(2),Id(3),Index(4),Definition(S(5),false),(decimal)N(6),(int)Integer(7,0,100));
                return Task.CompletedTask;
            });
            case "JobPriority":case "JobCancel":return Defer(ct=>{Target(id);EditJob(S(1),name=="JobCancel"?null:(int)Integer(2,0,100));return Task.CompletedTask;});
            case "JobStatus":return state.FleetJobs.FirstOrDefault(x=>x.Name==S(1))?.Status??"Unknown";
            case "JobResolve":return Defer(ct=>{ResolveJob(S(1),Integer(2,0,1)==1);return Task.CompletedTask;});
            case "Dispatch":return Defer(ct=>Dispatch(id,Id(1),new(Id(2),Index(3)),N(4),false,ct));
            case "Unload":return Defer(ct=>Unload(id,Id(1),new(Id(2),Index(3)),new(Id(4),Index(5)),ct));
            default:throw new InvalidOperationException(name);
        }
    }
}
