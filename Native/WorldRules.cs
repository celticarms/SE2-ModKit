using Keen.Game2.Simulation.GameSystems.PCU;
using Keen.Game2.Simulation.GameSystems.Physicss;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.GameSystems.Sun;
using Keen.Game2.Simulation.GameSystems.Weather;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.Game2.Simulation.RuntimeSystems.WorldSettings;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Core.Systems.Sun;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private long nextRules;
    private TimeSpan? savePeriod;
    private PhysicsSessionConfiguration? physicsConfig;

    private void OpenWorldRules()
    {
        var definitions=Singleton<DefinitionManager>.Instance;
        try
        {
            var saves=definitions.GetDefinitionsOfTypeAndDescendants<SaveSessionComponentDefinition>()
                .Select(d=>d.AutosaveTime).Distinct().Take(2).ToArray();
            if(saves.Length==1) savePeriod=saves[0];
        }
        catch(Exception ex) { Report(ex); }
        try { physicsConfig=definitions.GetConfiguration<PhysicsSessionConfiguration>(); }
        catch(Exception ex) { Report(ex); }
    }

    private bool warnedSun;
    private SunDirections? ReadSun(SunSessionComponent? sun)
    {
        if(sun==null) return null;
        try
        {
            // The serialized start angle is a 3D direction. The running session
            // reports azimuth/elevation, which SunSettings converts to a vector.
            var data=new SunSessionComponentObjectBuilder();
            sun.Serialize(data);
            var angles=sun.GetSunDirection();
            var sky=new SunSettings { Azimuth=angles.Azimuth,Elevation=angles.Elevation };
            static WorldPoint? Unit(Vector3 v)
            {
                double length=Math.Sqrt(v.X*v.X+v.Y*v.Y+v.Z*v.Z);
                return double.IsFinite(length) && length>1e-6 ? new(v.X/length,v.Y/length,v.Z/length) : null;
            }
            return Unit(data.StartAngle) is { } start && Unit(sky.Normal) is { } current ? new(start,current) : null;
        }
        catch(Exception ex)
        {
            if(!warnedSun) Report(ex);
            warnedSun=true;
            return null;
        }
    }

    // SE2's unanchored-grid component requires support when the optional override is absent.
    private bool GridsNeedSupport => Session.SessionComponents.TryGet<StaticGridsOverridesComponent>()?.GridsNeedSupport ?? true;

    private void SampleWorldRules()
    {
        var now=Environment.TickCount64;
        if(now<nextRules) return;
        nextRules=now+1000;
        try
        {
            var services=Session.SessionComponents;
            var sun=services.TryGet<SunSessionComponent>();
            var weather=services.TryGet<WeatherSessionComponent>();
            var save=services.TryGet<SaveSessionComponent>();
            var world=services.TryGet<WorldSettingsSessionComponent>();
            var pcu=services.TryGet<PCUSessionComponent>();
            var player=LocalIdentity();
            var rules=new WorldRules {
                Sun=ReadSun(sun), SunRotation=sun?.SunRotation, SunPeriod=sun?.SunPeriod, Weather=weather?.GlobalWeatherEnabled,
                GridsNeedSupport=GridsNeedSupport,
                Autosave=save?.EnableAutosave, AutosavePeriod=save==null ? null : savePeriod,
                BackpackLifetime=world?.BackpackRemovalTimeout, DeadCharacterLifetime=world?.DeadCharacterRemovalTimeout,
                PcuUsed=pcu?.TotalPCU, MaxPcuPerPlayer=pcu?.MaxPerPlayerPCU,
                MaxSpeed=physicsConfig?.MaximumSpeedLinear, MaxCharacterSpeed=physicsConfig?.MaximumCharacterSpeedLinear,
                GravityMultiplier=physicsConfig?.GravityMultiplier, LocalIdentity=player.IsValid() ? (long)player : null,
                PersonalCreative=player.IsValid() ? services.TryGet<GameModeSessionComponent>()?.IsPersonalCreative(player) : null
            };
            if(WorldRuleAccess.Current!=rules) WorldRuleAccess.Current=rules;
        }
        catch(Exception ex) { WorldRuleAccess.Current=null; Report(ex); }
    }
}
