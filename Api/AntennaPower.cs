using System.Collections.Concurrent;

namespace SE2ML;

public sealed record AntennaSpec(Guid ComponentId,float MaxBroadcastRadius) : BlockSpecialization(ComponentId);

/// <summary>Radius is in metres. The message flag controls only the HUD label.</summary>
public sealed record RadioReading(float Radius,bool Enabled,bool Broadcasting,string HudText,bool BroadcastCustomMessage);

/// <summary>Electrical supply in MW at the last sample. Available power may be less than the rated output.</summary>
public readonly record struct PowerOutput(float CurrentMW,float AvailableMW,float RatedMW)
{
    public float Ratio => AvailableMW>0 ? Math.Clamp(CurrentMW/AvailableMW,0,1) : 0;
}

internal static class PowerOutputAccess
{
    internal static readonly ConcurrentDictionary<long,PowerOutput> Current=new();
}
internal static class RadioAccess
{
    internal static Func<long,long,string?,bool,CancellationToken,Task<bool>>? Update;
}

public sealed partial class ModContext
{
    public PowerOutput? GetPowerOutput(long id) =>
        !WorldStopping.IsCancellationRequested && PowerOutputAccess.Current.TryGetValue(id,out var power) ? power : null;

    /// <summary>Set the antenna's native message and visibility in a local server world.</summary>
    public async Task<bool> SetAntennaHudAsync(long id,string text,bool visible=true,CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return await EditRadio(id,text,visible,cancellationToken).ConfigureAwait(false);
    }

    /// <summary>SE2 uses power on the entire antenna block to enable radio service.</summary>
    public Task<bool> SetAntennaEnabledAsync(long id,bool enabled,CancellationToken cancellationToken=default) =>
        EditRadio(id,null,enabled,cancellationToken);

    private async Task<bool> EditRadio(long id,string? text,bool value,CancellationToken cancellationToken)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancellationToken);
        linked.Token.ThrowIfCancellationRequested();
        if(!BlockSystems.CanEdit(this,id) || Session?.LocalPlayerId is not long viewer ||
            GetDevice(id)?.Radio==null || Volatile.Read(ref RadioAccess.Update) is not { } handler) return false;
        return await handler(id,viewer,text,value,linked.Token).ConfigureAwait(false);
    }
}
