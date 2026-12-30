namespace SE2ML;

public enum SuitGas { Oxygen, Hydrogen }

/// <summary>Native air resource around the character, independent of suit storage.</summary>
public readonly record struct AmbientAirInfo(string? Resource,float DensityKgPerCubicMeter)
{
    // AirData exposes density, not oxygen partial pressure. Use unit density as the reference.
    public float? OxygenLevel => !float.IsFinite(DensityKgPerCubicMeter) || DensityKgPerCubicMeter<0 ? null :
        Resource=="Oxygen" ? Math.Min(1f,DensityKgPerCubicMeter) : 0f;
}

public sealed partial record CharacterInfo
{
    public AmbientAirInfo? AmbientAir { get; init; }
}

internal readonly record struct SuitGasEdit(long CharacterId,long IdentityId,Guid BodyDefinition,Guid Stat,
    SuitGas Gas,float Before,float Level)
{
    internal static SuitGasEdit? Prepare(SessionInfo? session,long characterId,SuitGas gas,float level)
    {
        if(!(level is >=0 and <=1) || gas is not (SuitGas.Oxygen or SuitGas.Hydrogen) ||
            session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer,
                Character:{ IsAlive:true,DefinitionId:Guid definition } body } ||
            viewer==0 || body.IdentityId!=viewer || characterId==0 || body.EntityId!=characterId ||
            body.Motion==CharacterMotion.Dead || !session.CharacterDefinitions.TryGetValue(definition,out var profile) ||
            profile.Resources.IsDefaultOrEmpty) return null;
        var before=gas==SuitGas.Oxygen ? body.OxygenLevel : body.HydrogenLevel;
        if(before is not (>=0 and <=1)) return null;
        var name=gas==SuitGas.Oxygen ? "Oxygen" : "Hydrogen";
        var resource=profile.Resources.FirstOrDefault(s=>s.Resource==name);
        if(resource==null || resource.Stat==Guid.Empty || !(resource.Capacity>0 && float.IsFinite(resource.Capacity)) ||
            profile.Resources.Count(s=>s.Resource==name || s.Stat==resource.Stat)!=1) return null;
        return new(characterId,viewer,definition,resource.Stat,gas,before.Value,level);
    }

    // Reject stale snapshots and derive the absolute target from the live range, including nonzero minima.
    internal bool TryTarget(float current,float min,float max,out float value)
    {
        value=default;
        float range=max-min;
        if(!(range>0 && float.IsFinite(range) && current>=min && current<=max &&
            Level is >=0 and <=1) || (current-min)/range!=Before) return false;
        value=Level==1 ? max : min+range*Level;
        return value>=min && value<=max;
    }
}

internal static class SuitGasAccess
{
    internal static Func<SuitGasEdit,CancellationToken,Task<bool>>? Set;
}

public sealed partial class ModContext
{
    /// <summary>Set the local living character's gas fraction in [0,1]. The server rechecks the body,
    /// stat, sampled level and game rules. This command does not move gas into another container.</summary>
    public async Task<bool> SetSuitGasLevelAsync(long characterId,SuitGas gas,float level,
        CancellationToken cancellationToken=default)
    {
        using var source=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancellationToken);
        source.Token.ThrowIfCancellationRequested();
        if(SuitGasEdit.Prepare(Session,characterId,gas,level) is not { } edit ||
            Volatile.Read(ref SuitGasAccess.Set) is not { } request) return false;
        return await request(edit,source.Token).ConfigureAwait(false);
    }
}
