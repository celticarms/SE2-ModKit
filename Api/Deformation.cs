namespace SE2ML;

public readonly record struct DeformationReading(float BeforeMetres,float AfterMetres)
{
    public float HitPoints { get; init; }
}
internal static class DeformationAccess
{
    internal static Func<long,long,float?,CancellationToken,Task<DeformationReading>>? Change;
}

public sealed partial class Block
{
    /// <summary>Measure the magnitude of the block's centroid offset from grid bones.</summary>
    public Task<DeformationReading> InspectDeformationAsync(CancellationToken token=default)=>Bend(null,token);

    /// <summary>Displace interior grid bones along local grid Y by up to 50 mm per request.</summary>
    public Task<DeformationReading> DentAsync(float metres,CancellationToken token=default)=>
        metres is >0 and <=.05f?Bend(metres,token):throw new ArgumentOutOfRangeException(nameof(metres));

    /// <summary>Reset native deformation for an owned block. Shared boundary bones can affect neighbours.</summary>
    public async Task<DeformationReading> StraightenAsync(CancellationToken token=default)
    {
        var result=await Bend(0,token).ConfigureAwait(false);
        for(int i=0;i<8 && result.AfterMetres>.00001f;i++){
            await Task.Delay(100,token).ConfigureAwait(false);
            var check=await InspectDeformationAsync(token).ConfigureAwait(false);
            result=new(result.BeforeMetres,check.AfterMetres);
        }
        return result;
    }

    async Task<DeformationReading> Bend(float? offset,CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        stop.Token.ThrowIfCancellationRequested();
        if(!Exists || context.Session is not {LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long player} ||
            Volatile.Read(ref DeformationAccess.Change) is not {} change)
            throw new InvalidOperationException("Requires a local server and live block.");
        return await change(Id,player,offset,stop.Token).ConfigureAwait(false);
    }
}
