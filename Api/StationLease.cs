namespace SE2ML;

public sealed partial class ScriptStation
{
    public bool IsIdle { get { lock(gate) return !busy && !disposed && schedule == null; } }

    public async Task RunExclusiveAsync(Func<ScriptCall,CancellationToken,Task> work, CancellationToken ct)
    {
        lock (gate)
        {
            if (!IsIdle || !Program.Operational) return;
            busy = true;
        }
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct,shutdown.Token,Program.Lifetime);
            var grid = api.GetBlock(Program.BlockId)!.GridId;
            var world = ScriptWorld.Create(api,Program,grid,true,this);
            await work(new ScriptCall(world,"",[],_=>throw new InvalidOperationException("Use direct operations."),stop.Token),stop.Token);
        }
        finally { lock (gate) busy = false; }
    }
}
