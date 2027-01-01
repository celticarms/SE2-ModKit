using SE2ML;
namespace FleetOps;

public sealed class Entry : SE2Mod
{
    public static readonly ScriptSignature[] Commands = [
        new("DutyOff",""),
        new("ResumeShift",""),
        new("ShuttleCycle",""),
        new("ShuttleReturn",""),
        new("ShuttleRun",""),
        new("TravelSite","nn"),
        new("AutoRepair","nn"),
        new("ShiftLeft","n", 'n'),
        new("RepairSupply","nn"),
        new("FleetDuty","nn"),
        new("FleetStock","nnsnn"),
        new("QueueShift","nnnnnn"),
        new("FleetShift","nnnnnn"),
        new("MineShift","nnnnnn"),
        new("ShuttleRoute","nnnnn"),
        new("ShuttleMine","nnnn"),
        new("ShuttleAssign","nnnnnsn"),
        new("ShuttleCare","nnnnn"),
        new("ShuttleStatus","n", 's'),
        new("ShuttleResolve","nn"),
        new("ShuttleReset","n"),
        new("MineOrder","nssnn"),
        new("OreDue","ns", 'n'),
        new("MineLoop","nnsnnnn"),
        new("MineBuffered","nnnnnnnnn"),
        new("MineFleet","nnnnnnnn"),
        new("FeedBuffer","nnsn"),
        new("FeedOre","nnn"),
        new("Excavate","nnsnnn"),
    ];
    private IDisposable? registration;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModContext, State> states = new();
    private State Get(ModContext host)=>states.GetValue(host,h=>new State(h));
    private State? active;
    private HudWindow? dashboard;
    private sealed class Cleanup(Action release) : IDisposable { public void Dispose()=>release(); }
    private IDisposable Attach(ModContext host)
    {
        var state=Get(host);
        if(host.Id=="ScriptDesk") active=state;
        var service=state.StartFleetService();
        return new Cleanup(()=>{
            service.Dispose();
            states.Remove(host);
            if(active==state){active=null;dashboard?.Dispose();dashboard=null;}
        });
    }
    private string Open()
    {
        if(active==null)return "Enable ScriptDesk in a saved world.";
        if(dashboard?.IsOpen==true)return "Fleet dashboard already open.";
        dashboard?.Dispose();
        dashboard=active.CreateFleetDashboard();
        return dashboard.TryOpen()?"Fleet dashboard opened.":"Close the other window first.";
    }
    protected override void OnLoad()
    {
        Api.Terminal.Button("Fleet dashboard",(block,ct)=>{Api.WriteToConsole(Open());return Task.CompletedTask;},block=>Api.CanProgramBlock(block.Id));
        Api.RegisterCommand(Api.Id,"Open fleet dashboard",(_,ct)=>Task.FromResult(Open()));
        registration=Api.RegisterScriptLibrary(Commands,call=>new Actions(call,Get(call.Api)).Invoke(),Attach);
    }
    protected override void OnUnload()=>registration?.Dispose();
}
