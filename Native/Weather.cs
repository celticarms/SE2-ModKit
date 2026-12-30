using System.Reflection;
using Keen.Game2.Simulation.GameSystems.GameTimes;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Weather;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Wind;
using Keen.Game2.Simulation.GameSystems.Weather;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;
using Keen.VRage.Voxels.Components;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private static long nextWeatherId;
    private readonly Dictionary<Entity,(long Id,WeatherEventComponent Event)> storms=new(ReferenceEqualityComparer.Instance);
    // The per-event resource data is private. Only read its typed definition when available.
    private static readonly FieldInfo? resourceWeatherDefinition=typeof(WeatherResourceEffectorGeneratorComponent)
        .GetField("_definition",BindingFlags.Instance|BindingFlags.NonPublic);

    private void OpenWeather()
    {
        foreach(var entity in Session.Entities) TrackWeather(entity);
        SampleWeather();
        Volatile.Write(ref WeatherAccess.Remove,RemoveWeather);
    }
    private void CloseWeather()
    {
        Volatile.Write(ref WeatherAccess.Remove,null);
        WeatherAccess.Current=[];
        storms.Clear();
    }
    private void TrackWeather(Entity entity)
    {
        if(!closed && entity.TryGet<WeatherEventComponent>() is { } weather)
            storms.TryAdd(entity,(Interlocked.Increment(ref nextWeatherId),weather));
    }
    private void ForgetWeather(Entity entity)
    {
        if(storms.Remove(entity,out var old))
            WeatherAccess.Current=WeatherAccess.Current.Where(w=>w.Id!=old.Id).ToArray();
    }
    private static WeatherArea? ReadWeather(Entity entity,long id,WeatherEventComponent weather,DateTime now)
    {
        var sphere=weather.BoundingSphere;
        if(now<weather.StartTime || now-weather.StartTime>=weather.Duration ||
            !double.IsFinite(sphere.Radius) || sphere.Radius<=0) return null;
        var fade=WeatherIntensityHelper.ComputeTemporalIntensity(now,weather.StartTime,weather.Duration,weather.Transition);
        var p=sphere.Center;
        var planet=weather.Planet?.TryGet<VoxelPlanetComponent>()?.Id;
        var area=new WeatherArea(id,planet,weather.Name,new(p.X,p.Y,p.Z),sphere.Radius,
            now-weather.StartTime,weather.Duration,fade);
        if(entity.TryGet<WeatherResourceEffectorGeneratorComponent>() is { } source &&
            resourceWeatherDefinition?.GetValue(source) is WeatherResourceEffectorGeneratorDefinition def)
            area=area with { SolarOutputModifier=def.SolarOutputModifier,WindIntensityModifier=def.WindIntensityModifier };
        if(entity.Data.TryGet(out WindGeneratorData wind))
            area=area with { WindSpeed=wind.BaseSpeed*wind.CurrentGlobalScale*wind.CurrentGustFactor };
        return area;
    }
    private void SampleWeather()
    {
        if(Session.SessionComponents.TryGet<GameTimeSessionComponent>() is not { } clock || storms.Count==0)
        {
            WeatherAccess.Current=[];
            return;
        }
        var snapshot=new List<WeatherArea>(storms.Count);
        foreach(var (entity,entry) in storms)
        {
            try
            {
                if(ReadWeather(entity,entry.Id,entry.Event,clock.CurrentGameTime) is { } area) snapshot.Add(area);
            }
            catch(Exception ex) { Report(ex); }
        }
        WeatherAccess.Current=snapshot.ToArray();
    }
    private async Task<bool> RemoveWeather(long id,WorldPoint point,long player,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=player) return false;
        var identity=LocalIdentity();
        if(!identity.IsValid() || (long)identity!=player ||
            Session.SessionComponents.TryGet<GameModeSessionComponent>()?.IsPersonalCreative(identity)!=true ||
            Session.SessionComponents.TryGet<GameTimeSessionComponent>() is not { } clock ||
            Session.SessionComponents.TryGet<SimpleEntitySpawnerSessionComponent>() is not { } spawner) return false;
        var target=storms.FirstOrDefault(pair=>pair.Value.Id==id);
        if(target.Key==null || target.Key.TryGet<WeatherEventComponent>()!=target.Value.Event ||
            ReadWeather(target.Key,id,target.Value.Event,clock.CurrentGameTime) is not { } current ||
            current.IntensityAt(point)<=0) return false;
        // Use the server's delete operation only on the exact event selected by the caller.
        spawner.DeleteEntity(target.Key);
        ForgetWeather(target.Key);
        return true;
    }
}
