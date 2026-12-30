using System.Collections.Immutable;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.VRage.Core;
using Keen.VRage.Core.Model;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.Core.Render.Materials.Templates;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Extensions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Materials;

namespace SE2ML.Native;

public sealed partial class ClientObserver
{
    // Use the renderer's keyed material layer. Never mutate a source material or clear another layer.
    private sealed class EmissionLayer(BlockModelRenderer renderer)
    {
        private readonly BlockModelRenderer owner=renderer;
        private readonly Dictionary<string,(StringId Name,MaterialDefinition Material)> originals=new(StringComparer.Ordinal);
        private ImmutableDictionary<string,RenderAccess.EmissionRequest>? last;
        private ResourceHandle<ModelAsset> handle;
        private RenderAccess.Target? destination;
        private bool installed;
        internal bool Matches(BlockModelRenderer model)=>ReferenceEquals(owner,model);
        internal void Clear()
        {
            if(installed) owner.SetMaterialReplacements(this,null);
            if(destination!=null)destination.Rendered=ImmutableDictionary<string,RenderAccess.EmissionRequest>.Empty;
            last=null;
            installed=false;
        }

        private static MaterialDefinition? LocalCopy(MaterialDefinition material,EmissiveStyle style)
        {
            // Copy only render data. A registry clone could inherit the original definition ID.
            if(material.DefaultState==null) return null;
            var c=style.Color;
            var color=new ColorSRGB(c.R,c.G,c.B,c.A);
            if(material is EmissiveMaterialDefinition plain)
            {
                var copy=new EmissiveMaterialDefinition();
                plain.AssignToDefinition(copy);
                copy.SetRuntimeState(plain.DefaultState);
                copy.Color=color;
                copy.EmissivityMultiplier=plain.EmissivityMultiplier*style.Intensity;
                return copy;
            }
            if(material is PBREmissiveMaterialDefinition pbr)
            {
                var copy=new PBREmissiveMaterialDefinition();
                pbr.AssignToDefinition(copy);
                copy.SetRuntimeState(pbr.DefaultState);
                var scaled=(color.ToLinear()*style.Intensity).ToSRGB();
                copy.EmissiveColor=new ColorSRGB(scaled.R,scaled.G,scaled.B,c.A);
                return copy;
            }
            return null;
        }

        internal void Apply(RenderAccess.Target target)
        {
            var current=owner.CurrentFullModelHandle;
            if(target.Emitters==null || !current.Equals(handle))
            {
                Clear();
                target.Emitters=null;
                if(!current.TryGetMetadata(out AssetModelMetadata meta)) return;
                originals.Clear();
                if(meta.MaterialAssignment!=null)
                    foreach(var (mesh,id) in meta.MaterialAssignment)
                        if(mesh.Id.String is { Length:>0 } name &&
                            Singleton<DefinitionManager>.Instance.TryGetDefinition<MaterialDefinition>(id,out var material) &&
                            material is EmissiveMaterialDefinition or PBREmissiveMaterialDefinition)
                            originals[name]=(mesh.Id,material);
                handle=current;
                target.Emitters=originals.Keys.ToImmutableHashSet(StringComparer.Ordinal);
            }
            var requests=target.CurrentEmission();
            if(ReferenceEquals(last,requests)) return;
            if(requests.IsEmpty) { Clear(); last=requests; return; }
            var accepted=ImmutableDictionary.CreateBuilder<string,RenderAccess.EmissionRequest>();
            var pairs=ImmutableArray.CreateBuilder<MeshPartMaterialPair>();
            foreach(var (name,request) in requests)
                if(originals.TryGetValue(name,out var source) && LocalCopy(source.Material,request.Style) is { } local)
                { pairs.Add(new(source.Name,local)); accepted[name]=request; }
            if(pairs.Count==0) Clear();
            else
            {
                var map=new Dictionary<ResourceHandle<ModelAsset>,ImmutableArray<MeshPartMaterialPair>>
                    { [handle]=pairs.ToImmutable() };
                owner.SetMaterialReplacements(this,
                    new DictionaryReader<ResourceHandle<ModelAsset>,ImmutableArray<MeshPartMaterialPair>>(map));
                destination=target;
                target.Rendered=accepted.ToImmutable();
                installed=true;
            }
            last=requests;
        }
    }

    private bool emissionWarning;
    private void ReleaseEmission(AppliedVisual visual)
    {
        try { visual.Emission?.Clear(); }
        catch(Exception ex) { ReportEmission(ex); }
        visual.Emission=null;
    }
    private void ReportEmission(Exception ex)
    {
        if(!emissionWarning) LoaderRuntime.Log($"Local emissive materials unavailable: {ex.Message}");
        emissionWarning=true;
    }
    private void ApplyEmission(RenderAccess.Target target,AppliedVisual visual,BlockModelRenderer? renderer)
    {
        if(!target.FindEmitters) return;
        if(renderer==null)
        {
            target.Emitters=null;
            return;
        }
        try
        {
            if(visual.Emission==null || !visual.Emission.Matches(renderer))
            {
                ReleaseEmission(visual);
                target.Emitters=null;
                visual.Emission=new(renderer);
            }
            visual.Emission.Apply(target);
        }
        catch(Exception ex) { ReportEmission(ex); }
    }
    private void ForgetVisual(long id)
    {
        if(visuals.Remove(id,out var old)) ReleaseEmission(old);
    }
    private void ClearVisuals()
    {
        foreach(var old in visuals.Values) ReleaseEmission(old);
        visuals.Clear();
    }
}
