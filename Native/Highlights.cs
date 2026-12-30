using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.EngineComponents;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;

namespace SE2ML.Native;

public sealed partial class ClientObserver
{
    private readonly Dictionary<long,(long Version,LocalHighlight Style)> requestedHighlights=[];
    private readonly Dictionary<long,(RenderId Model,LocalHighlight Style,MeshEffectHandle Handle)> highlights=[];
    private bool highlightWarning;

    private void BeginHighlights(SessionInfo info)
    {
        if(info is { LocalOnly:true,IsServer:true,IsDedicated:false }) HighlightAccess.Collect(requestedHighlights);
        else requestedHighlights.Clear();
        foreach(long id in highlights.Keys)
            if(!requestedHighlights.ContainsKey(id)) RemoveHighlight(id);
    }

    private void UpdateHighlight(long id,ModelEntity model)
    {
        if(!requestedHighlights.TryGetValue(id,out var request)) return;
        if(highlights.TryGetValue(id,out var current))
        {
            if(model.IsValid && current.Model.Equals(model.Id) && current.Style==request.Style) return;
            RemoveHighlight(id);
        }
        if(!model.IsValid) return;
        try
        {
            var color=request.Style.Color;
            var effect=new HighlightProperties(new ColorSRGB(color.R,color.G,color.B,color.A),request.Style.PulseSeconds);
            var handle=RenderEngineComponent.Instance.RenderContracts.GetMeshEffectSystem().CreateHighlight(model,effect);
            highlights[id]=(model.Id,request.Style,handle);
        }
        catch(Exception ex) { WarnHighlight(ex); }
    }
    private void RemoveHighlight(long id)
    {
        if(!highlights.Remove(id,out var current)) return;
        try { current.Handle.Dispose(); }
        catch(Exception ex) { WarnHighlight(ex); }
    }
    private void WarnHighlight(Exception ex)
    {
        if(!highlightWarning) LoaderRuntime.Log($"Local highlight unavailable: {ex.Message}");
        highlightWarning=true;
    }
    private void CloseHighlights()
    {
        foreach(long id in highlights.Keys.ToArray()) RemoveHighlight(id);
        requestedHighlights.Clear();
    }
}
