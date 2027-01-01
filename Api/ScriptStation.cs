namespace SE2ML;

public sealed record ScriptFrame(int Line,string Detail);
public sealed record ScriptDocument(BlockLanguage Language,string Source,string Storage="");

/// <summary>One explicit installation per terminal. Saved code is inert until the player or mod runs it.</summary>
public sealed partial class ScriptStation : IDisposable
{
    private readonly ModContext api;
    private readonly ModSettings settings;
    private const string Key="BlockScript.v1";
    private readonly object gate=new();
    private ScriptDocument document;
    private BlockScript? compiled;
    private ScriptResult? last;
    private Exception? failure;
    private readonly CancellationTokenSource shutdown=new();
    private IDisposable? schedule;
    private bool busy,disposed;
    private long generation;
    public bool Scheduled {get {lock(gate)return schedule!=null;}}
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
        Program.Released=Dispose;
        try { Program.Storage=document.Storage; api.Stations[id]=this; }
        catch { Program.Dispose();throw; }
    }

    /// <summary>Compile before replacing either the installed script or its on-disk source.</summary>
    public void Install(string source,BlockLanguage language=BlockLanguage.CSharp)
    {
        var next=BlockScript.Compile(source,language);
        lock(gate)
        {
            Program.DemandAccess();
            if(busy)throw new InvalidOperationException("Wait for the active run.");
            StopSchedule();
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
            if(busy)throw new InvalidOperationException("Script busy.");
            last=null;failure=null;
            try
            {
                compiled??=BlockScript.Compile(document.Source,document.Language);
                var block=api.GetBlock(self.BlockId)??throw new InvalidOperationException("Block removed.");
                var power=api.GetResourceSupply(block.GridId)?.Consumed??0;
                var result=compiled.Run(new(argument,document.Storage,power,block.GridName??"",trigger.ToString()){World=ScriptWorld.Create(api,self,block.GridId,false)},token:self.Lifetime);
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
    /// <summary>Evaluate first, then apply queued device commands serially. Earlier game effects cannot be rolled back.</summary>
    public Task<ScriptResult> RunAsync(string argument="",CancellationToken token=default)=>
        RunCore(argument,null,token);

    /// <summary>Trace a draft against live reads. Never apply commands or persist storage.</summary>
    public Task<ScriptFrame[]> PreviewAsync(string source,BlockLanguage language,string argument="")=>Task.Run(()=>{
        Program.DemandAccess();
        var block=api.GetBlock(Program.BlockId)??throw new InvalidOperationException("Block removed.");
        var frames=new List<ScriptFrame>();
        void Trace(int line,string value)
        {
            if(frames.Count<128)frames.Add(new(line,value.Length>160?value[..160]:value));
        }
        var input=new ScriptInput(argument,Document.Storage,api.GetResourceSupply(block.GridId)?.Consumed??0,block.GridName??""){
            World=ScriptWorld.Create(api,Program,block.GridId,true,this),Trace=Trace};
        try
        {
            var result=BlockScript.Compile(source,language).Run(input,token:Program.Lifetime);
            frames.Add(new(0,$"Dry run: {result.Steps} steps. First {frames.Count} records."));
        }
        catch(BlockScriptError e){frames.Add(new(e.Line,e.Message));}
        return frames.ToArray();
    });

    internal async Task<ScriptResult> RunCore(string argument,long? expected,CancellationToken token,string? trigger=null,long sourceId=0,ScriptDebugSession? debug=null)
    {
        ScriptDocument saved;
        BlockScript code;
        CancellationTokenSource stop;
        lock(gate)
        {
            token.ThrowIfCancellationRequested();
            if(expected.HasValue && generation!=expected)throw new OperationCanceledException();
            if(disposed || busy || !Program.Operational)throw new InvalidOperationException("Block busy or unavailable.");
            saved=document;
            code=compiled??=BlockScript.Compile(saved.Source,saved.Language);
            stop=CancellationTokenSource.CreateLinkedTokenSource(token,shutdown.Token,Program.Lifetime);
            busy=true;last=null;failure=null;
        }
        using(stop)
        try
        {
            var block=api.GetBlock(Program.BlockId)??throw new InvalidOperationException("Block removed.");
            var world=ScriptWorld.Create(api,Program,block.GridId,true,this);
            var input=new ScriptInput(argument,saved.Storage,api.GetResourceSupply(block.GridId)?.Consumed??0,
                block.GridName??"",trigger??(expected.HasValue?"Scheduled":"Terminal")){World=world,SourceId=sourceId,Debug=debug};
            var result=await Task.Run(()=>code.Run(input,token:stop.Token),stop.Token).ConfigureAwait(false);
            await world.ApplyAsync(stop.Token).ConfigureAwait(false);
            lock(gate)
            {
                stop.Token.ThrowIfCancellationRequested();
                Program.DemandAccess();
                if(saved.Storage!=result.Storage)
                {
                    var updated=saved with {Storage=result.Storage};
                    settings.Write(Key,updated);
                    document=updated;
                }
                Program.Storage=result.Storage;
                return last=result;
            }
        }
        catch(Exception e){lock(gate)failure=e;throw;}
        finally{lock(gate)busy=false;}
    }

    /// <summary>Explicit session-only schedule. First run follows the delay. A failure stops further runs.</summary>
    public void Schedule(TimeSpan period,string argument="")
    {
        if(period.TotalSeconds is <1 or >3600)throw new ArgumentOutOfRangeException(nameof(period));
        if(argument.Length>BlockScript.MaxText)throw new ArgumentException("Argument too long.");
        lock(gate)
        {
            Program.DemandAccess();
            if(busy)throw new InvalidOperationException("Script busy.");
            StopSchedule();
            long version=generation;
            schedule=api.Every(period,async ct=>{
                try
                {
                    await RunCore(argument,version,ct).ConfigureAwait(false);
                }
                catch(Exception e)
                {
                    lock(gate)
                    {
                        if(generation!=version)return;
                        failure=e;
                        StopSchedule();
                        api.Log($"Script {Program.BlockId} stopped: {e.Message}");
                    }
                }
            });
        }
    }

    public void StopSchedule()
    {
        lock(gate)
        {
            generation++;
            unsubscribe?.Invoke();unsubscribe=null;
            listeners=[];
            schedule?.Dispose();
            schedule=null;
        }
    }
    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;
            disposed=true;
            api.Stations.TryRemove(new KeyValuePair<long,ScriptStation>(Program.BlockId,this));
            StopSchedule();
            shutdown.Cancel();
            foreach(var slot in panels)api.ReleaseTextSurface(slot.Block,slot.Index);
            panels.Clear();
            shutdown.Dispose();
            Program.Dispose();
        }
    }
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
