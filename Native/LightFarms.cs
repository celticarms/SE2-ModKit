using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights.Point;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights.Spot;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    // Only dedicated lamps are eligible. A ship's spotlights and control lamps on other devices
    // can use the same visual components.
    private static LightSpec? DescribeLamp(LightDefinition definition,string? kind)
    {
        bool spot=definition is SpotLightDefinition;
        if(spot ? kind!="LightSpot" : definition is not PointLightDefinition || kind is not ("LightCorner" or "LightInterior")) return null;
        float max=definition.MaxLightBrightness,falloff=definition.FalloffRangeMultiplier;
        if(!float.IsFinite(max) || max<=0 || !float.IsFinite(falloff) || falloff<=0) return null;
        float radius=LampRadius(new ColorLinear(1,1,1,1),max,falloff);
        float? cone=definition is SpotLightDefinition s ? s.OuterAngle*(180f/MathF.PI) : null;
        return new(definition.Guid,spot,max,falloff,radius,cone);
    }
    private static float LampRadius(ColorLinear color,float brightness,float falloff) =>
        brightness<=0 ? 0 : LightRadiusHelper.GetOptimalAttenuationRadius(
            new ColorLinear(color.R*brightness,color.G*brightness,color.B*brightness,color.A),falloff);

    // The placed defaults live in prefab builders. Keep an unknown default when two prefabs disagree.
    private static void ReadLampDefaults(Dictionary<Guid,BlockSpecialization> found)
    {
        var known=new Dictionary<Guid,(float Brightness,float Radius)?>();
        try
        {
            foreach(var prefab in Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<PrefabDefinition>())
            {
                if(prefab.Composition is not { } composition || composition.Definitions.IsDefaultOrEmpty) continue;
                foreach(var component in composition.Definitions)
                {
                    if(component is not CubeBlockDefinition cube || found.GetValueOrDefault(cube.Guid) is not LightSpec spec) continue;
                    var sources=prefab.Get().ObjectBuilders.OfType<LightObjectBuilder>().Take(2).ToArray();
                    if(sources.Length!=1) continue;
                    var source=sources[0];
                    float value=source.LightBrightness;
                    float radius=LampRadius(source.LightColor,value,spec.FalloffMultiplier);
                    if(!float.IsFinite(value) || value<0 || value>spec.MaximumBrightness || !float.IsFinite(radius)) continue;
                    if(known.TryGetValue(cube.Guid,out var prior) && prior!=(value,radius)) known[cube.Guid]=null;
                    else known[cube.Guid]=(value,radius);
                }
            }
            foreach(var (id,initial) in known)
                if(initial is { } lamp && found[id] is LightSpec spec)
                    found[id]=spec with { InitialBrightness=lamp.Brightness,InitialRadiusMeters=lamp.Radius };
        }
        catch(Exception ex) { LoaderRuntime.Log($"Lamp defaults unavailable: {ex.Message}"); }
    }

    private static LightComponent? Lamp(CubeBlockComponent block)
    {
        LightComponent? light=null;
        foreach(var component in block.Entity.Components)
            if(component is LightComponent candidate)
            {
                if(light!=null) return null;
                light=candidate;
            }
        return light;
    }
    private static LightReading ReadLamp(LightComponent lamp,LightSpec spec)
    {
        var color=lamp.LightColor.ToSRGB();
        return new(new(color.R,color.G,color.B,color.A),lamp.LightBrightness,
            LampRadius(lamp.LightColor,lamp.LightBrightness,spec.FalloffMultiplier),spec);
    }
    private static Func<DeviceInfo>? LightReader(CubeBlockComponent block,long id,Func<DeviceKind,DeviceInfo> read)
    {
        if(Lamp(block) is not { } light || DescribeLamp(light.Definition,block.Definition.BlockKind?.Name.TextId.String) is not { } spec)
            return null;
        return ()=>read(spec.Reflector ? DeviceKind.ReflectorLight : DeviceKind.InteriorLight) with { Light=ReadLamp(light,spec) };
    }

    private async Task<bool> WriteLight(long id,long viewer,LightChange change,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=viewer || (!MayUseUnrestricted(id,viewer) && !OwnsUnrestrictedDeviceGrid(id,viewer,true)) ||
            !powered.TryGetValue(id,out var block) || block.IsDestroyed ||
            Lamp(block) is not { } lamp || DescribeLamp(lamp.Definition,block.Definition.BlockKind?.Name.TextId.String) is not { } spec ||
            !LightAccess.Valid(change,spec)) return false;
        var color=change.Color is { } c ? new ColorSRGB(c.R,c.G,c.B,c.A).ToLinear() : lamp.LightColor;
        var brightness=change.Brightness;
        if(change.RadiusMeters is float radius)
        {
            // SE2 derives attenuation range from colour and brightness. Reject unreachable
            // radii rather than changing the lamp's colour or bypassing its maximum intensity.
            float lo=0,hi=spec.MaximumBrightness;
            if(radius>LampRadius(color,hi,spec.FalloffMultiplier)) return false;
            for(int i=0;i<24 && radius>0;i++)
            {
                float mid=(lo+hi)*.5f;
                if(LampRadius(color,mid,spec.FalloffMultiplier)<radius) lo=mid;
                else hi=mid;
            }
            brightness=radius==0 ? 0 : hi;
            if(MathF.Abs(LampRadius(color,brightness.Value,spec.FalloffMultiplier)-radius)>.01f) return false;
        }
        if(change.Color.HasValue) lamp.LightColor=color;
        if(brightness.HasValue) lamp.LightBrightness=brightness.Value;
        if(DeviceAccess.Current.TryGetValue(id,out var previous) && previous.Light!=null)
            DeviceAccess.Current.TryUpdate(id,previous with { Light=ReadLamp(lamp,spec) },previous);
        return true;
    }
}
