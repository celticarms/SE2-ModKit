namespace SE2ML;

public sealed record ScriptPause(int Line,IReadOnlyDictionary<string,object> Variables);

public sealed class ScriptDebugSession
{
    private readonly object sync=new();
    private readonly HashSet<int> points;
    private readonly CancellationTokenSource cancel;
    private TaskCompletionSource<bool>? waiting;
    private bool step;
    private ScriptPause? pause;
    public ScriptPause? Paused {get{lock(sync)return pause;}}
    public Task<ScriptResult> Completion {get;}

    internal ScriptDebugSession(ScriptStation station,IEnumerable<int> lines,string argument,CancellationToken ct)
    {
        points=lines.Take(65).ToHashSet();
        if(points.Count is 0 or >64 || points.Any(x=>x<1 || x>BlockScript.MaxSource+1))
            throw new ArgumentException("Choose 1 to 64 breakpoint lines.");
        cancel=CancellationTokenSource.CreateLinkedTokenSource(ct);
        Completion=Run(station,argument);
    }
    private async Task<ScriptResult> Run(ScriptStation station,string argument)
    {
        try{return await station.RunCore(argument,null,cancel.Token,debug:this).ConfigureAwait(false);}
        finally{lock(sync)cancel.Dispose();}
    }
    public bool Resume(bool singleStep=false)
    {
        lock(sync)return waiting?.TrySetResult(singleStep)==true;
    }
    public void Abort(){lock(sync)if(!Completion.IsCompleted)try{cancel.Cancel();}catch(ObjectDisposedException){}}
    internal void Before(int line,Dictionary<string,object> values,CancellationToken token)
    {
        if(!step && !points.Contains(line))return;
        var signal=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(sync)
        {
            pause=new(line,new Dictionary<string,object>(values));
            waiting=signal;
        }
        try{step=signal.Task.WaitAsync(TimeSpan.FromSeconds(90),token).GetAwaiter().GetResult();}
        finally{lock(sync){pause=null;waiting=null;}}
    }
}

public sealed partial class ScriptStation
{
    public ScriptDebugSession Debug(IEnumerable<int> lines,string argument="",CancellationToken token=default)
    {
        lock(gate)
        {
            if(Scheduled || busy || disposed)throw new InvalidOperationException("Stop the station before debugging.");
            return new(this,lines,argument,token);
        }
    }
}
