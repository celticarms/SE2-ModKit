namespace SE2ML;

/// <summary>Bind a service panel to the selected machine. Dispose on teardown.
/// Use the same repair callbacks for custom controls and automated maintenance.</summary>
public sealed class MaintenanceTerminal : IDisposable
{
    readonly Block lead;
    readonly MaintenanceLog journal;
    readonly HydraulicStation station;
    readonly ServiceDamage damage;
    readonly ServiceDamage? rod;
    readonly ProtectedMachine machine;
    readonly InventoryKey stock;
    readonly Guid spare;
    readonly IDisposable registration;
    int busy,disposed;
    volatile string message="Ready";
    public MaintenanceTerminal(Block lead,MaintenanceLog journal,HydraulicStation station,ServiceDamage damage,
        ProtectedMachine machine,InventoryKey stock,Guid spare,ServiceDamage? rod=null)
    {
        this.lead=lead;
        this.journal=journal;
        this.station=station;
        this.damage=damage;
        this.rod=rod;
        this.machine=machine;
        this.stock=stock;
        this.spare=spare;
        registration=lead.Context.Terminal.RegisterBlockTab(lead.Info.DefinitionId,"Maintenance",Controls);
    }

    public IReadOnlyList<TerminalWidget> Controls(Block selected)
    {
        if(selected.Context!=lead.Context || selected.Id!=lead.Id || !lead.Exists || Volatile.Read(ref disposed)!=0)return [];
        var log=journal.Read();
        var component=rod?.Saved!=null?rod:damage;
        var shape=component.Saved;
        bool idle=!machine.Moving && Volatile.Read(ref busy)==0;
        TerminalWidget Label(string key,string text)=>new(new(key,text,TerminalKind.Label));
        TerminalWidget Button(string key,string text,bool enabled,Func<Task<string>> work)=>
            new(new TerminalField(key,text,TerminalKind.Button){Enabled=enabled},edit=>{if(enabled)_ = RunButton(work);});
        var token=lead.Context.WorldStopping;
        return [
            Label("life",$"Wear {log.Life.Wear:P3}   Fatigue {log.Life.Fatigue:P4}"),
            Label("travel",$"Travel {log.Life.TravelMetres:F2} m   Dent {(shape?.ShiftMetres??0)*1000:F2} mm"),
            Label("fluid",$"Tank {station.ReservoirLitres:F3} L   Lost {log.LostLitres:F3} L"),
            Label("status",$"{machine.Fault} / {station.Inspect()}   {message}"),
            Label("last",log.History.Length==0?"No service events":$"#{log.Sequence} {log.History[^1].Action} {log.History[^1].Utc:u}"),
            new(new("stop","Emergency stop",TerminalKind.Button),e=>{machine.EmergencyStop();lead.Context.Terminal.Refresh();}),
            Button("straighten",component==rod?"Straighten rod":"Straighten component",idle && shape!=null,async ()=>{
                var check=await component.RepairAsync(token);
                if(check.AfterMetres>.00001f)return "Dent remains";
                journal.Record(ServiceAction.Straightened);
                return "Straightened";
            }),
            Button("seal","Replace seal (1 spare)",idle && log.Leaking,async ()=>
                await journal.ReplaceSealAsync(stock,spare,token)?"Seal fitted":"Missing spare"),
            Button("fill","Refill from stock",idle && !log.Leaking,async ()=>{
                var n=await station.RefillAsync(stock,token);
                if(n>0)journal.Record(ServiceAction.Refilled,litres:n);
                return $"Transferred {n} L";
            }),
            Button("reset","Reset interlock",idle && !log.Leaking && shape==null,()=>
                Task.FromResult(station.Inspect()==MachineFault.None && machine.TryReset()?"Reset":"Fault remains")),
            new(new("refresh","Refresh readings",TerminalKind.Button),e=>lead.Context.Terminal.Refresh())
        ];
    }
    async Task RunButton(Func<Task<string>> work)
    {
        if(Volatile.Read(ref disposed)!=0 || machine.Moving || Interlocked.Exchange(ref busy,1)!=0)return;
        try{message=await work().ConfigureAwait(false);}
        catch(Exception ex){message="Service refused";lead.Context.Log(ex.Message);}
        finally{Volatile.Write(ref busy,0);lead.Context.Terminal.Refresh();}
    }
    public void Dispose(){Interlocked.Exchange(ref disposed,1);registration.Dispose();}
}
