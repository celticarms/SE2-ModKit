namespace SE2ML;

public enum ScriptEvent { Timer, Button, Inventory, Production, Power, Sensor, Door, Connector }

public sealed partial class ScriptStation
{
    private Action? unsubscribe;
    private ScriptEvent? listening;
    public ScriptEvent? Listening { get { lock(gate)return listening; } }

    /// <summary>Run on a single source. Bursts coalesce and changes during the handler are ignored.</summary>
    public void Listen(ScriptEvent kind,long source)
    {
        if(!Enum.IsDefined(kind))throw new ArgumentOutOfRangeException(nameof(kind));
        lock(gate)
        {
            Program.DemandAccess();
            if(busy)throw new InvalidOperationException("Script busy.");
            var grid=api.GetBlock(Program.BlockId)!.GridId;
            var scope=new ScriptWorld(api,Program,grid,false);
            scope.ValidateSource(source,kind);
            StopSchedule();
            long version=generation;
            int pending=0,running=0;
            void Signal(long id)
            {
                if(id==source && Volatile.Read(ref running)==0)Interlocked.Exchange(ref pending,1);
            }
            void Timer(TimerActivation e)=>Signal(e.BlockId);
            void Button(ButtonPress e)=>Signal(e.BlockId);
            void Inventory(InventoryChange e)=>Signal(e.Inventory.BlockId);
            void Production(ProductionCompletion e)=>Signal(e.BlockId);
            void Power(PowerChange e)=>Signal(e.BlockId);
            switch(kind)
            {
                case ScriptEvent.Timer:api.TimerActivated+=Timer;unsubscribe=()=>api.TimerActivated-=Timer;break;
                case ScriptEvent.Button:api.ButtonPressed+=Button;unsubscribe=()=>api.ButtonPressed-=Button;break;
                case ScriptEvent.Inventory:api.InventoryChanged+=Inventory;unsubscribe=()=>api.InventoryChanged-=Inventory;break;
                case ScriptEvent.Production:api.ProductionCompleted+=Production;unsubscribe=()=>api.ProductionCompleted-=Production;break;
                case ScriptEvent.Power:api.PowerChanged+=Power;unsubscribe=()=>api.PowerChanged-=Power;break;
                default:
                    var watch=api.Block(source)!.Watch(e=>{
                        var before=e.Before.Device;
                        var after=e.After?.Device;
                        if(kind switch {
                            ScriptEvent.Sensor=>before?.Sensor?.Active!=after?.Sensor?.Active,
                            ScriptEvent.Door=>before?.Door?.Motion!=after?.Door?.Motion,
                            _=>before?.Connected!=after?.Connected
                        })Signal(source);
                    });
                    unsubscribe=watch.Dispose;
                    break;
            }
            listening=kind;
            try
            {
                schedule=api.Every(TimeSpan.FromMilliseconds(250),async ct=>{
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        new ScriptWorld(api,Program,grid,false).ValidateSource(source,kind);
                        if(Interlocked.Exchange(ref pending,0)==0)return;
                        Interlocked.Exchange(ref running,1);
                        try
                        {
                            await RunCore(source.ToString(System.Globalization.CultureInfo.InvariantCulture),version,ct,kind.ToString(),source).ConfigureAwait(false);
                        }
                        finally{Volatile.Write(ref running,0);}
                    }
                    catch(Exception e)
                    {
                        lock(gate)
                        {
                            if(generation!=version)return;
                            failure=e;StopSchedule();
                            api.Log($"Script {Program.BlockId} listener stopped: {e.Message}");
                        }
                    }
                });
            }
            catch{StopSchedule();throw;}
        }
    }
}
