using System.ComponentModel;
using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.EngineComponents;
using Keen.VRage.Render.Options;

namespace SE2ML.Native;

public sealed partial class ClientObserver
{
    private readonly ArmorEdgeOutput edgeOutput=new();
    private RenderOptionsPart2? observedGraphics;
    private int graphicsChanged;
    private bool edgeWarning;

    private void OnGraphicsChanged(object? sender,PropertyChangedEventArgs args)=>
        Interlocked.Exchange(ref graphicsChanged,1);

    private void ObserveGraphics(RenderOptionsPart2? graphics)
    {
        if(ReferenceEquals(observedGraphics,graphics)) return;
        if(observedGraphics!=null) observedGraphics.PropertyChanged-=OnGraphicsChanged;
        observedGraphics=graphics;
        if(graphics!=null) graphics.PropertyChanged+=OnGraphicsChanged;
        Interlocked.Exchange(ref graphicsChanged,1);
    }

    // Only change the active armor shader variant. Never call the options setter,
    // rewrite material definitions, or serialize the player's preferences.
    private static void ApplyArmorShader(bool visible)
    {
        var config=Singleton<DefinitionManager>.Instance.GetConfiguration<RenderOptionsConfiguration>();
        if(config==null || config.ArmorBevelMaterialOptions.IsDefaultOrEmpty)
            throw new NotSupportedException("No armor bevel materials.");
        var choices=config.ArmorBevelMaterialOptions;
        foreach(var choice in choices)
        {
            int on=choice.GetOptionIndex(RenderOptions.ArmorBevel.Enabled);
            int off=choice.GetOptionIndex(RenderOptions.ArmorBevel.Disabled);
            if(choice.Options==null || on<0 || off<0 || on==off)
                throw new NotSupportedException("Incomplete armor bevel material options.");
        }
        var materials=RenderEngineComponent.Instance.RenderContracts.GetMaterialSystem();
        var mode=visible ? RenderOptions.ArmorBevel.Enabled : RenderOptions.ArmorBevel.Disabled;
        foreach(var choice in choices)
            materials.SetMaterialOptions(choice.Options,choice.GetOptionIndex(mode));
    }

    private void ApplyArmorEdges(SessionInfo info)
    {
        var request=info.IsDedicated ? null : ClientAccess.ArmorEdges?.Uniform;
        if(request==null && observedGraphics==null && !edgeOutput.Active) return;
        try
        {
            var graphics=Singleton<VRageCore>.Instance.Engine.FirstOrDefault<IOptions>()?.TryGetPart<RenderOptionsPart2>();
            if(graphics==null) return;
            ObserveGraphics(graphics);
            edgeOutput.Update(request,graphics.ArmorBevel==RenderOptions.ArmorBevel.Enabled,
                Interlocked.Exchange(ref graphicsChanged,0)!=0,ApplyArmorShader);
            if(request==null) ObserveGraphics(null);
            edgeWarning=false;
        }
        catch(Exception ex)
        {
            if(!edgeWarning) LoaderRuntime.Log($"Armor bevel override unavailable: {ex.Message}");
            edgeWarning=true;
        }
    }

    private void CloseArmorEdges()
    {
        try
        {
            if(edgeOutput.Active && observedGraphics is { } graphics)
                edgeOutput.Update(null,graphics.ArmorBevel==RenderOptions.ArmorBevel.Enabled,false,ApplyArmorShader);
        }
        catch(Exception ex) { LoaderRuntime.Log($"Armor bevel restoration failed: {ex.Message}"); }
        finally { ObserveGraphics(null); }
    }
}
