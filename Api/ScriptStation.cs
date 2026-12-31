namespace SE2ML;

public sealed record ScriptDocument(BlockLanguage Language,string Source,string Storage="");

/// <summary>One explicit installation per terminal. Saved code is inert until the player or mod runs it.</summary>
public sealed class ScriptStation : IDisposable
{
    private readonly ModContext api;
    private readonly ModSettings settings;
    private const string Key="BlockScript.v1";
    private readonly object gate=new();
    private ScriptDocument document;
    private BlockScript? compiled;
    private ScriptResult? last;
    private Exception? failure;
    public BlockProgram Program { get; }
    public ScriptDocument Document { get { lock(gate)return document; } }
    public ScriptResult? LastResult { get { lock(gate)return last; } }
    public string? LastError { get { lock(gate)return failure?.Message; } }

    internal ScriptStation(ModContext owner,long id)
    {
        api=owner;
        if(!owner.CanProgramBlock(id))throw new InvalidOperationException("Edit permission required.");
        settings=owner.Block(id)!.Settings;
        document=settings.Read(Key,new ScriptDocument(BlockLanguage.CSharp,"Echo(Grid);\nEcho(PowerMW);\nStorage = Argument;"));
        if(document.Source is not {Length:<=BlockScript.MaxSource} || document.Storage is not {Length:<=BlockScript.MaxText} ||
           !Enum.IsDefined(document.Language))throw new InvalidDataException("Invalid script document.");
        Program=owner.RegisterProgrammableBlock(id,"Block script",Execute);
        try { Program.Storage=document.Storage; }
        catch { Program.Dispose();throw; }
    }

    /// <summary>Compile before replacing either the installed script or its on-disk source.</summary>
    public void Install(string source,BlockLanguage language=BlockLanguage.CSharp)
    {
        var next=BlockScript.Compile(source,language);
        lock(gate)
        {
            Program.DemandAccess();
            var updated=new ScriptDocument(language,source,document.Storage);
            settings.Write(Key,updated);
            document=updated;compiled=next;last=null;failure=null;
        }
    }
    public ScriptResult Run(string argument="",ProgramTrigger source=ProgramTrigger.Terminal)
    {
        lock(gate)
        {
            failure=null;
            if(!Program.TryRun(argument,source))
                throw failure ?? new InvalidOperationException("Block unavailable, busy, unpowered or access denied.");
            return last!;
        }
    }
    private void Execute(BlockProgram self,string argument,ProgramTrigger trigger)
    {
        lock(gate)
        {
            last=null;failure=null;
            try
            {
                compiled??=BlockScript.Compile(document.Source,document.Language);
                var block=api.GetBlock(self.BlockId)??throw new InvalidOperationException("Block removed.");
                var power=api.GetResourceSupply(block.GridId)?.Consumed??0;
                var result=compiled.Run(new(argument,document.Storage,power,block.GridName??"",trigger.ToString()),token:self.Lifetime);
                self.DemandAccess();
                if(document.Storage!=result.Storage)
                {
                    var updated=document with {Storage=result.Storage};
                    settings.Write(Key,updated);
                    document=updated;
                }
                self.Storage=result.Storage;
                last=result;
            }
            catch(Exception e){failure=e;throw;}
        }
    }
    public void Dispose()=>Program.Dispose();
}

public sealed partial class ModContext
{
    /// <summary>Host eligibility independent of power and whether an existing program is installed.</summary>
    public bool CanProgramBlock(long id)
    {
        if(JobStopping.IsCancellationRequested ||
           Session is not {LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer} || viewer==0 ||
           DeviceAccess.Current.GetValueOrDefault(id)?.Kind is not (DeviceKind.Switch or DeviceKind.Terminal))return false;
        if(OwnershipAccess.CanEdit(id))return true;
        return OwnershipAccess.Blocks.TryGetValue(id,out var block) && block.BareBlock &&
            block.ViewerId==viewer && block.OwnerId==viewer &&
            OwnershipAccess.Grids.TryGetValue(block.GridId,out var grid) &&
            grid.OwnerId==viewer && grid.ViewerId==viewer && grid.CanBuild==true;
    }

    public ScriptStation InstallScriptStation(long blockId)=>new(this,blockId);
    public HudWindow CreateScriptEditor(ScriptStation station)
    {
        if(station.Program.Owner!=this)throw new ArgumentException("Station belongs to another mod.");
        return new HudWindow(this,"scripts","Block script"){ScriptEditor=new(station)};
    }
}
