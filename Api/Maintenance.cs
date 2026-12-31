using System.Collections.Immutable;

namespace SE2ML;

public enum ServiceAction { Stroke, Dent, Leak, Straightened, Welded, SealReplaced, Refilled, RodReplaced }
public sealed record ServiceEntry(long Sequence,DateTimeOffset Utc,ServiceAction Action,RodLife Life,decimal Litres,float DentMetres);
public sealed record ServiceRecord(long Sequence,RodLife Life,decimal LostLitres,bool Leaking,
    ImmutableArray<ServiceEntry> History);

/// <summary>A mod's service journal for one named grid, block location and definition in a saved world.
/// The latest 128 events are retained along with cumulative fluid loss and current rod life.</summary>
public sealed class MaintenanceLog
{
    readonly Block owner;
    readonly ModSettings settings;
    int servicing;
    readonly string Key;
    static readonly object Gate=new();
    public MaintenanceLog(Block block,Guid serial=default)
    {
        owner=block;
        settings=block.Settings;
        Key=$"SE2ML.Maintenance.v1.{serial:N}";
    }
    public ServiceRecord Read()
    {
        var state=settings.Read<ServiceRecord>(Key,new(0,default,0,false,[]));
        if(state.Sequence<0 || state.LostLitres<0 || state.History.IsDefault ||
            state.History.Length!=Math.Min(128,state.Sequence) ||
            state.Sequence>0 && state.History[^1].Sequence!=state.Sequence || !Valid(state.Life))
            throw new InvalidDataException("Invalid maintenance record.");
        return state;
    }

    static bool Valid(RodLife life)=>double.IsFinite(life.Wear+life.Fatigue+life.TravelMetres) &&
        life.Wear>=0 && life.Fatigue>=0 && life.TravelMetres>=0;

    /// <summary>Consume one designated spare from an accessible stock inventory to clear a recorded leak.
    /// Use one journal per service job. Inventory edits and journal writes are separate operations.</summary>
    public async Task<bool> ReplaceSealAsync(InventoryKey stock,Guid spare,CancellationToken token=default)
    {
        if(Interlocked.Exchange(ref servicing,1)!=0)return false;
        try{
            if(!Read().Leaking || !owner.Exists || stock.BlockId==0 || spare==Guid.Empty)return false;
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(owner.Context.WorldStopping,token);
            if(await owner.Context.RemoveItemsAsync(stock,spare,1,stop.Token).ConfigureAwait(false)!=1)return false;
            Record(ServiceAction.SealReplaced);
            return true;
        }finally{Volatile.Write(ref servicing,0);}
    }

    /// <summary>Record only completed work. Rod replacement archives the retired life and starts a fresh rod.</summary>
    public ServiceRecord Record(ServiceAction action,RodLife? updated=null,decimal litres=0,float dentMetres=0)
    {
        lock(Gate){
            var old=Read();
            var life=updated??old.Life;
            if(!Enum.IsDefined(action) || (action==ServiceAction.Stroke)!=updated.HasValue ||
                !Valid(life) || life.TravelMetres<old.Life.TravelMetres || life.Fatigue<old.Life.Fatigue ||
                life.Wear<old.Life.Wear || litres<0 || (action is ServiceAction.Leak or ServiceAction.Refilled)!=(litres>0) ||
                !float.IsFinite(dentMetres) || dentMetres<0 || (action==ServiceAction.Dent)!=(dentMetres>0))
                throw new ArgumentException("Invalid service measurement.");
            var entry=new ServiceEntry(checked(old.Sequence+1),DateTimeOffset.UtcNow,action,life,litres,dentMetres);
            var history=old.History.Length==128?old.History.RemoveAt(0):old.History;
            var next=new ServiceRecord(entry.Sequence,action==ServiceAction.RodReplaced?default:life,
                old.LostLitres+(action==ServiceAction.Leak?litres:0),
                action==ServiceAction.Leak || old.Leaking && action!=ServiceAction.SealReplaced,history.Add(entry));
            settings.Write(Key,next);
            return next;
        }
    }
}
