using SE2ML;

public sealed class Entry : SE2Mod
{
    private readonly Dictionary<long,ScriptStation> stations=new();
    private ScriptStation? station;
    private HudWindow? editor,fleet;
    private readonly object gate=new();

    protected override void OnLoad()
    {
        Api.Terminal.Button("Fleet dashboard",(block,ct)=>{
            ct.ThrowIfCancellationRequested();
            lock(gate)Api.WriteToConsole(Command(["fleet"]));
            return Task.CompletedTask;
        },block=>Api.CanProgramBlock(block.Id));
        Api.Terminal.Button("Edit block script",(block,ct)=>{
            ct.ThrowIfCancellationRequested();
            lock(gate)Api.WriteToConsole(Command(["edit",block.Id.ToString()]));
            return Task.CompletedTask;
        },block=>Api.CanProgramBlock(block.Id));
        Api.RegisterCommand(Api.Id,"List, edit, run, schedule, stop or release a script terminal",async (args,ct)=>{
            if(args.Length>0 && args[0]=="run")
            {
                ScriptStation? target;
                lock(gate)target=station;
                if(target==null)return "Select a terminal first.";
                var output=await target.RunAsync(string.Join(" ",args.Skip(1)),ct);
                return $"{output.Steps} steps\n{output.Output}";
            }
            lock(gate)return Command(args);
        });
    }

    private string Command(string[] args)
    {
        if(args.Length==1 && args[0]=="fleet")
        {
            if (fleet?.IsOpen == true) return "Fleet dashboard is already open.";
            fleet?.Dispose();
            fleet=Api.CreateFleetDashboard();
            return fleet.TryOpen()?"Fleet dashboard opened. Close the console.":"Close the other window first.";
        }
        if(args.Length==0 || args[0]=="list")
        {
            var rows=Api.GetBlocks().Where(b=>Api.GetDevice(b.Id) is
                {Working:true} && Api.CanProgramBlock(b.Id) && (Api.GetBlockProgram(b.Id) is not {} active || stations.GetValueOrDefault(b.Id)?.Program==active))
                .Take(16).Select(b=>$"{b.Id} {b.GridName} / {b.Properties?.Name}").ToArray();
            return rows.Length==0?"No available working terminals.":string.Join("\n",rows);
        }
        if(args[0]=="release"){Release();return "Released. Saved code retained.";}
        if(args.Length==2 && args[0]=="edit" && long.TryParse(args[1],out long id))
        {
            if(station?.Program.BlockId!=id || Api.GetBlockProgram(id)!=station.Program)
            {
                if(!stations.TryGetValue(id,out var next) || Api.GetBlockProgram(id)!=next.Program)
                {
                    foreach(var pair in stations.ToArray())
                        if(Api.GetBlockProgram(pair.Key)!=pair.Value.Program)stations.Remove(pair.Key);
                    if(stations.Count>=8)return "Release stations before adding more.";
                    stations[id]=next=Api.InstallScriptStation(id);
                }
                editor?.Dispose();editor=null;station=next;
            }
            editor??=Api.CreateScriptEditor(station);
            return editor.TryOpen()?"Editor opened. Close the console.":"Close the other window first.";
        }
        if(args.Length==3 && args[0]=="on" && station!=null &&
            Enum.TryParse<ScriptEvent>(args[1],true,out var kind) && long.TryParse(args[2],out var source))
        {
            station.ListenMany([..station.Listeners,new(kind,source)]);
            return $"Watching {kind} on {source}.";
        }
        if(args[0]=="stop" && station!=null){station.StopSchedule();return "Schedule stopped.";}
        if(args[0]=="status" && station!=null)return $"Scheduled={station.Scheduled} Events={station.Listeners.Length} {station.LastError??station.LastResult?.Output}";
        if(args[0]=="every" && args.Length>=2 && station!=null && int.TryParse(args[1],out var seconds) && seconds is >=1 and <=3600)
        {
            station.Schedule(TimeSpan.FromSeconds(seconds),string.Join(" ",args.Skip(2)));
            return $"Running every {seconds}s.";
        }
        return "ScriptDesk list | fleet | edit ID | run [argument] | every 1-3600 [argument] | on EVENT ID | status | stop | release";
    }
    private void Release()
    {
        lock(gate)
        {
            fleet?.Dispose();fleet=null;
            editor?.Dispose();editor=null;
            foreach(var item in stations.Values)item.Dispose();
            stations.Clear();station=null;
        }
    }
    private IDisposable? service;
    protected override void OnWorldLoaded(WorldInfo world)=>service=Api.StartFleetService();
    protected override void OnWorldUnloaded(WorldInfo world){service?.Dispose();Release();}
    protected override void OnUnload(){service?.Dispose();Release();}
}
