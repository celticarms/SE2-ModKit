using SE2ML;
namespace FreightOps;

public sealed class Entry : SE2Mod
{
    public static readonly ScriptSignature[] Commands = [
        new("DispatchResume",""),
        new("PostJob","nsnnnsnn"),
        new("JobPriority","nsn"),
        new("JobCancel","ns"),
        new("JobStatus","ns", 's'),
        new("JobResolve","nsn"),
        new("Dispatch","nnnnn"),
        new("Unload","nnnnnn"),
    ];
    private IDisposable? registration;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModContext, State> states = new();
    private State Get(ModContext host)=>states.GetValue(host,h=>new State(h));
    protected override void OnLoad()
    {
        registration=Api.RegisterScriptLibrary(Commands,call=>new Actions(call,Get(call.Api)).Invoke());
    }
    protected override void OnUnload()=>registration?.Dispose();
}
