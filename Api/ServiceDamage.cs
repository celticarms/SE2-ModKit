namespace SE2ML;

public sealed record DentState(float CommandMetres,float ShiftMetres);
public sealed record StressDamage(double StressMPa,float HitPoints,DeformationReading Shape);

/// <summary>Journal-backed deformation and one-shot overload damage. Use one binding per component.</summary>
public sealed class ServiceDamage
{
    readonly Block block;
    readonly ModSettings settings;
    readonly string key;
    int busy;
    public ServiceDamage(Block block,Guid serial)
    {
        if(serial==Guid.Empty)throw new ArgumentException("A stable service serial is required.");
        this.block=block;
        settings=block.Settings;
        key=$"SE2ML.Dent.v1.{serial:N}";
    }
    public DentState? Saved=>settings.Read<DentState?>(key,null);
    void Enter(){
        if(Interlocked.Exchange(ref busy,1)!=0)throw new InvalidOperationException("Service operation in progress.");
    }
    public async Task<DeformationReading> RestoreAsync(CancellationToken token=default)
    {
        Enter();
        try{
            var saved=Saved;
            var shape=await block.InspectDeformationAsync(token).ConfigureAwait(false);
            if(saved==null || shape.AfterMetres>.00001f)return shape;
            return await block.DentAsync(saved.CommandMetres,token).ConfigureAwait(false);
        }finally{Volatile.Write(ref busy,0);}
    }
    /// <summary>Call on a measured load sample. At or above yield, dent once and optionally
    /// deal a fraction of current hit points (up to 10%). Re-arm only after straightening.</summary>
    public async Task<StressDamage?> ObserveAsync(double stressMPa,double yieldMPa,float dentMetres,
        float healthFraction=0,CancellationToken token=default)
    {
        if(!double.IsFinite(stressMPa)||stressMPa<0||!double.IsFinite(yieldMPa)||yieldMPa<=0 ||
            !(healthFraction is >=0 and <=.1f) || !(dentMetres is >0 and <=.05f))throw new ArgumentOutOfRangeException();
        if(stressMPa<yieldMPa)return null;
        Enter();
        try{
            if(Saved!=null)return null;
            var shape=await block.DentAsync(dentMetres,token).ConfigureAwait(false);
            if(!(shape.AfterMetres>.00001f))throw new InvalidOperationException("Dent not measurable.");
            settings.Write(key,new DentState(dentMetres,shape.AfterMetres));
            var api=block.Context;
            float amount=shape.HitPoints*healthFraction;
            if(amount>0 && !await api.ApplyBlockDamageAsync(new(block.Id,amount,"Structural stress"),token).ConfigureAwait(false))
                throw new InvalidOperationException("Dent recorded but native damage refused.");
            return new(stressMPa,amount,shape);
        }finally{Volatile.Write(ref busy,0);}
    }
    public async Task<DeformationReading> RepairAsync(CancellationToken token=default)
    {
        Enter();
        try{
            var saved=Saved??throw new InvalidOperationException("No recorded dent.");
            var shape=await block.InspectDeformationAsync(token).ConfigureAwait(false);
            if(shape.AfterMetres>.00001f && Math.Abs(shape.AfterMetres-saved.ShiftMetres)>.00001f)
                throw new InvalidOperationException("Shape changed. Inspect before repair.");
            var result=await block.StraightenAsync(token).ConfigureAwait(false);
            if(result.AfterMetres<=.00001f)settings.Delete(key);
            return result;
        }finally{Volatile.Write(ref busy,0);}
    }
}
