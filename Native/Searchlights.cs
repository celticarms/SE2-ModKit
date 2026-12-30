using Keen.VRage.Library.Reflection.DependencyInjections;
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
        private List<IDisposable> leases=[];
        private sealed record Lamp(ColorSRGB Tint,float Strength):IAssignableToDefinition<PBREmissiveMaterialDefinition>
        {
            public void AssignToDefinition(PBREmissiveMaterialDefinition material)
            {
                material.EmissiveColor=Tint;
                material.EmissivityMultiplier=Strength;
            }
        }
        private bool installed;
        internal bool Matches(BlockModelRenderer model)=>ReferenceEquals(owner,model);
        internal void Clear()
        {
            if(installed) owner.SetMaterialReplacements(this,null);
            if(destination!=null)destination.Rendered=ImmutableDictionary<string,RenderAccess.EmissionRequest>.Empty;
            last=null;
            installed=false;
            foreach(var lease in leases)lease.Dispose();
            leases.Clear();
        }

        private static MaterialDefinition? LocalCopy(MaterialDefinition material,EmissiveStyle style,List<IDisposable> retain)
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
                var factory=DisposableSingleton<CachedRuntimeMaterialsFactory<PBREmissiveMaterialDefinitionObjectBuilder,PBREmissiveMaterialDefinition,Lamp>>.Instance;
                var lease=factory.Create(new Lamp(color,pbr.EmissivityMultiplier*style.Intensity),pbr);
                retain.Add(lease);
                return lease.Material;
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
            var next=new List<IDisposable>();
            try
            {
                foreach(var (name,request) in requests)
                    if(originals.TryGetValue(name,out var source) && LocalCopy(source.Material,request.Style,next) is { } local)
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
                    (next,leases)=(leases,next);
                }
                last=requests;
            }finally{foreach(var lease in next)lease.Dispose();}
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
