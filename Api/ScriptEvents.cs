namespace SE2ML;

public enum ScriptEvent { Timer, Button, Inventory, Production, Power, Sensor, Door, Connector, Message }
public readonly record struct ScriptListener(ScriptEvent Kind,long Source);

public sealed partial class ModContext
{
    internal event Action<long,long,string>? ScriptMessage;
    internal void Deliver(long sender,long receiver,string text)=>ScriptMessage?.Invoke(sender,receiver,text);
}

public sealed partial class ScriptStation
{
    private Action? unsubscribe;
    private ScriptListener[] listeners=[];
    public ScriptListener[] Listeners {get {lock(gate)return [..listeners];}}
    public ScriptEvent? Listening {get {lock(gate)return listeners.Length==1?listeners[0].Kind:null;}}
    public void Listen(ScriptEvent kind,long source)=>ListenMany(new ScriptListener(kind,source));

    public void ListenMany(params ScriptListener[] sources)
    {
        if(sources.Length is <1 or >8 || sources.Distinct().Count()!=sources.Length)
            throw new ArgumentException("Choose 1 to 8 distinct listeners.");
        lock(gate)
        {
            Program.DemandAccess();
            if(busy)throw new InvalidOperationException("Script busy.");
            var grid=api.GetBlock(Program.BlockId)!.GridId;
            var scope=ScriptWorld.Create(api,Program,grid,false);
            foreach(var item in sources)scope.ValidateSource(item.Source,item.Kind);
            StopSchedule();
            long version=generation;
            listeners=[..sources];
            var pending=new Dictionary<ScriptListener,string>();
            var sync=new object();
            ScriptListener? active=null;
            void Bind(ScriptListener item)
            {
                var (kind,source)=item;
                void Signal(long id,string? payload=null)
                {
                    if(id!=source)return;
                    lock(sync)if(active!=item)pending[item]=payload??source.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                void Receive(long sender,long receiver,string text)
                {
                    if(receiver==Program.BlockId)Signal(sender,text);
                }
                void Timer(TimerActivation e)=>Signal(e.BlockId);
                void Button(ButtonPress e)=>Signal(e.BlockId);
                void Inventory(InventoryChange e)=>Signal(e.Inventory.BlockId);
                void Production(ProductionCompletion e)=>Signal(e.BlockId);
                void Power(PowerChange e)=>Signal(e.BlockId);
                switch(kind)
                {
                    case ScriptEvent.Message:api.ScriptMessage+=Receive;unsubscribe+=()=>api.ScriptMessage-=Receive;break;
                    case ScriptEvent.Timer:api.TimerActivated+=Timer;unsubscribe+=()=>api.TimerActivated-=Timer;break;
                    case ScriptEvent.Button:api.ButtonPressed+=Button;unsubscribe+=()=>api.ButtonPressed-=Button;break;
                    case ScriptEvent.Inventory:api.InventoryChanged+=Inventory;unsubscribe+=()=>api.InventoryChanged-=Inventory;break;
                    case ScriptEvent.Production:api.ProductionCompleted+=Production;unsubscribe+=()=>api.ProductionCompleted-=Production;break;
                    case ScriptEvent.Power:api.PowerChanged+=Power;unsubscribe+=()=>api.PowerChanged-=Power;break;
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
                        unsubscribe+=watch.Dispose;
                        break;
                }
            }
            try
            {
                var bindings=listeners;
                foreach(var item in bindings)Bind(item);
                schedule=api.Every(TimeSpan.FromMilliseconds(250),async ct=>{
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        var live=ScriptWorld.Create(api,Program,grid,false);
                        foreach(var binding in bindings)live.ValidateSource(binding.Source,binding.Kind);
                        KeyValuePair<ScriptListener,string>[] batch;
                        lock(sync){batch=pending.ToArray();pending.Clear();}
                        foreach(var (item,arg) in batch)
                        {
                            live.ValidateSource(item.Source,item.Kind);
                            lock(sync)active=item;
                            try{await RunCore(arg,version,ct,item.Kind.ToString(),item.Source).ConfigureAwait(false);}
                            finally{lock(sync)active=null;}
                        }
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
