using System.Collections.Immutable;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Voxels.Components;

namespace SE2ML.Native;

internal static class WorldPlanets
{
    // Give the world catalog its own range at the far negative end of session IDs.
    internal static ImmutableArray<PlanetInfo> Capture(PlanetTrackerSessionComponent? tracker)
    {
        if(tracker==null) return [];
        var found=ImmutableArray.CreateBuilder<PlanetInfo>();
        foreach(var entry in tracker.Planets)
        {
            var planet=entry.Component;
            var center=((MatrixD)entry.Transform).Translation;
            if(!(planet.Radius>0) || !float.IsFinite(planet.Radius) ||
                !double.IsFinite(center.X) || !double.IsFinite(center.Y) || !double.IsFinite(center.Z)) continue;
            found.Add(new(long.MinValue+1+found.Count,planet.Id,planet.Name,
                new(center.X,center.Y,center.Z),planet.Radius,planet.RadiusWithMaxHills,planet.AtmosphereRadius));
        }
        return found.ToImmutable();
    }
}

public sealed partial class ClientObserver
{
    // Server samples usually arrive with the world. Allow a late client tracker to supply the catalog.
    private long nextPlanetRead;
    private SessionInfo WithPlanets(SessionInfo info)
    {
        if(!info.Planets.IsDefaultOrEmpty || Environment.TickCount64<nextPlanetRead) return info;
        nextPlanetRead=Environment.TickCount64+2000;
        try
        {
            var planets=WorldPlanets.Capture(Session.SessionComponents.TryGet<PlanetTrackerSessionComponent>());
            if(!planets.IsEmpty) return info with { Planets=planets };
        }
        catch(Exception ex)
        {
            nextPlanetRead=long.MaxValue;
            LoaderRuntime.Log($"Planet tracker unavailable: {ex.Message}");
        }
        return info;
    }
}
