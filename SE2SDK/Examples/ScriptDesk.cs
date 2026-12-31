using SE2ML;

public sealed class Entry : SE2Mod
{
    private ScriptStation? station;
    private HudWindow? editor;
    private readonly object gate=new();

    protected override void OnLoad()
    {
        Api.Terminal.Button("Edit block script",(block,ct)=>{
            ct.ThrowIfCancellationRequested();
            lock(gate)Api.WriteToConsole(Command(["edit",block.Id.ToString()]));
            return Task.CompletedTask;
        },block=>Api.CanProgramBlock(block.Id));
        Api.RegisterCommand(Api.Id,"List, edit, run or release a script terminal",(args,ct)=>{
            lock(gate)return Task.FromResult(Command(args));
        });
    }

    private string Command(string[] args)
    {
        if(args.Length==0 || args[0]=="list")
        {
            var rows=Api.GetBlocks().Where(b=>Api.GetDevice(b.Id) is
                {Working:true} && Api.CanProgramBlock(b.Id) && (Api.GetBlockProgram(b.Id) is not {} active || active==station?.Program))
                .Take(16).Select(b=>$"{b.Id} {b.GridName} / {b.Properties?.Name}").ToArray();
            return rows.Length==0?"No available working terminals.":string.Join("\n",rows);
        }
        if(args[0]=="release"){Release();return "Released. Saved code retained.";}
        if(args.Length==2 && args[0]=="edit" && long.TryParse(args[1],out long id))
        {
            if(station?.Program.BlockId!=id || Api.GetBlockProgram(id)!=station.Program)
            {
                var next=Api.InstallScriptStation(id);
                Release();station=next;
            }
            editor??=Api.CreateScriptEditor(station);
            return editor.TryOpen()?"Editor opened. Close the console.":"Close the other window first.";
        }
        if(args[0]=="run" && station!=null)
        {
            var result=station.Run(string.Join(" ",args.Skip(1)));
            return $"{result.Steps} steps\n{result.Output}";
        }
        return "ScriptDesk list | edit ID | run [argument] | release";
    }
    private void Release()
    {
        lock(gate)
        {
            editor?.Dispose();editor=null;
            station?.Dispose();station=null;
        }
    }
    protected override void OnWorldUnloaded(WorldInfo world)=>Release();
    protected override void OnUnload()=>Release();
}
