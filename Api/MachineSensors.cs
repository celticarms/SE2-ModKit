namespace SE2ML;

/// <summary>Named synchronous sample. Use fast, thread-safe callbacks. Exceptions fault the program.</summary>
public sealed class MachineSensor
{
    readonly Func<bool> read;
    public string Name {get;}
    public MachineSensor(string name,Func<bool> sample)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name=name;
        read=sample??throw new ArgumentNullException(nameof(sample));
    }
    public bool Read()=>read();
    public MachineSensor And(MachineSensor other)=>new($"({Name} AND {other.Name})",()=>Read() && other.Read());
    public MachineSensor Or(MachineSensor other)=>new($"({Name} OR {other.Name})",()=>Read() || other.Read());
    public MachineSensor Not()=>new($"NOT {Name}",()=>!Read());

    /// <summary>Schmitt trigger. Initially false until high is reached. Falls at low.</summary>
    public static MachineSensor Threshold(string name,Func<double> sample,double low,double high)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if(!double.IsFinite(low)||!double.IsFinite(high)||low>=high)throw new ArgumentException("Expected finite low below high.");
        bool state=false;
        var gate=new object();
        return new(name,()=>{
            lock(gate){
                double value=sample();
                if(!double.IsFinite(value))throw new InvalidOperationException($"Missing reading from {name}");
                return state=value>=high || state && value>low;
            }
        });
    }
}

public readonly record struct CollisionBeam(WorldPoint From,WorldPoint To);

public sealed partial class ModContext
{
    /// <summary>Nearest native hit across 1–32 world-space segments. Unindexed bodies count as hits.</summary>
    public async Task<CollisionHit?> DetectCollisionAsync(IEnumerable<CollisionBeam> beams,CancellationToken token=default)
    {
        var rays=beams.Take(33).ToArray();
        if(rays.Length is <1 or >32)throw new ArgumentOutOfRangeException(nameof(beams));
        CollisionHit? nearest=null;
        foreach(var ray in rays){
            var hits=await CastRayAsync(ray.From,ray.To,token).ConfigureAwait(false);
            if(hits.Length!=0 && (nearest==null || hits[0].Distance<nearest.Distance))nearest=hits[0];
        }
        return nearest;
    }
}
