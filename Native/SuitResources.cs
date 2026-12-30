using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Atmosphere;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Characters.Stats;
using Keen.VRage.Core;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class ClientObserver
{
    private bool airWarning;
    private AmbientAirInfo? ReadAir(Entity body)
    {
        try
        {
            if(!body.Data.TryGet(out AirData air) || !float.IsFinite(air.Density) || air.Density<0) return null;
            // AirData stores the resource's untranslated name. An empty resource is non-breathable.
            var name=air.Resource.String;
            if(name?.StartsWith("Resource",StringComparison.Ordinal)==true) name=name[8..];
            return new(string.IsNullOrEmpty(name) ? null : name,air.Density);
        }
        catch(Exception ex)
        {
            if(!airWarning) LoaderRuntime.Log($"Ambient air unavailable: {ex.Message}");
            airWarning=true;
            return null;
        }
    }
}

public sealed partial class BlockObserver
{
    private async Task<bool> SetSuitGas(SuitGasEdit edit,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { } session ||
            SuitGasEdit.Prepare(session,edit.CharacterId,edit.Gas,edit.Level)!=edit ||
            EditableCharacter(edit.CharacterId,edit.IdentityId,session) is not { } body ||
            !body.Components.OfType<CharacterComponent>().Any(c=>c.Definition.Guid==edit.BodyDefinition) ||
            body.Components.OfType<StatCollectionComponent>().FirstOrDefault() is not { } stats ||
            !Singleton<DefinitionManager>.Instance.TryGetDefinition<StatDefinition>(edit.Stat,out var stat) ||
            stats.IsLocked(stat) || stats.TryGetStat(stat) is not { } reading ||
            !edit.TryTarget(reading.Value,reading.MinValue,reading.MaxValue,out var target)) return false;
        token.ThrowIfCancellationRequested();
        if(reading.Value==target) return true;
        return stats.TrySetValue(stat,target,ignoreCreative:false) &&
            stats.TryGetStat(stat) is { } actual && actual.Value==target;
    }
}
