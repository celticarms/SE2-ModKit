using System.Collections.Immutable;
using System.Reflection;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Gravity;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Voxels.Components;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly Dictionary<Entity,GravityGeneratorComponent> gravitySources=new(ReferenceEqualityComparer.Instance);

    private void OpenGravity()
    {
        foreach(var entity in Session.Entities) TrackGravity(entity);
        Session.OnEntityAddedToScene.Add(TrackGravity);
        Session.OnEntityRemovedFromScene.Add(ForgetGravity);
        SampleGravityFields();
        Volatile.Write(ref GravityAccess.Query,SampleGravity);
    }

    private void CloseGravity()
    {
        Volatile.Write(ref GravityAccess.Query,null);
        Volatile.Write(ref GravityAccess.Current,null);
        gravityParameters.Clear();
        Session.OnEntityAddedToScene.Remove(TrackGravity);
        Session.OnEntityRemovedFromScene.Remove(ForgetGravity);
        gravitySources.Clear();
    }

    private void TrackGravity(Entity entity)
    {
        // The native API identifies a generator by its entity, not a component index.
        foreach(var component in entity.Components)
            if(component is GravityGeneratorComponent generator)
            {
                gravitySources[entity]=generator;
                break;
            }
    }

    private void ForgetGravity(Entity entity)
    {
        if(gravitySources.Remove(entity,out var generator)) gravityParameters.Remove(generator);
    }

    // The public component exposes acceleration, shape and range. Its serializer supplies
    // the two remaining profile parameters which are fixed at generator initialization.
    private readonly Dictionary<GravityGeneratorComponent,(float Radius,float Exponent)> gravityParameters=
        new(ReferenceEqualityComparer.Instance);
    private bool gravityWarning;
    private Action<GravityGeneratorComponent,GravityGeneratorObjectBuilder>? copyGravity;

    private GravityField? ReadField(Entity entity,GravityGeneratorComponent generator)
    {
        bool planet=entity.TryGet<VoxelPlanetComponent>()!=null;
        var block=entity.TryGet<CubeBlockComponent>();
        if(!planet && block==null || block is FunctionalBlockComponent { Working:false } ||
            generator.AffectDistance<=0 || generator.GravitationalAcceleration==0) return null;
        if(!gravityParameters.TryGetValue(generator,out var parameters))
        {
            copyGravity??=typeof(GravityGeneratorComponent).GetMethod("Serialize",
                BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(GravityGeneratorObjectBuilder)],null)
                ?.CreateDelegate<Action<GravityGeneratorComponent,GravityGeneratorObjectBuilder>>() ??
                throw new NotSupportedException("Gravity field profile unavailable.");
            var builder=new GravityGeneratorObjectBuilder();
            copyGravity(generator,builder);
            parameters=(builder.AccelerationDistance,builder.FallOffPower);
            gravityParameters.Add(generator,parameters);
        }
        var shape=generator.GravityShape switch
        {
            GravityShapeType.Spherical=>FieldShape.Sphere,
            GravityShapeType.Field=>FieldShape.Box,
            GravityShapeType.Cylindrical=>FieldShape.Cylinder,
            _=>throw new NotSupportedException("Unknown gravity field shape.")
        };
        if(!entity.Data.TryGet(out WorldTransform world))
            return null; // The entity can enter the scene before its first transform sample.
        return new(planet,shape,Point(world.Position),
            Point(WorldTransform.TransformDirection(Vector3D.Up,world)),
            Point(WorldTransform.TransformDirection(Vector3D.Right,world)),
            Point(WorldTransform.TransformDirection(Vector3D.Backward,world)),
            generator.AffectDistance,generator.GravitationalAcceleration,parameters.Radius,parameters.Exponent);
    }

    private void SampleGravityFields()
    {
        try
        {
            var fields=ImmutableArray.CreateBuilder<GravityField>(gravitySources.Count);
            foreach(var (entity,generator) in gravitySources)
                if(ReadField(entity,generator) is { } field) fields.Add(field);
            Volatile.Write(ref GravityAccess.Current,new GravitySnapshot(fields.ToImmutable()));
        }
        catch(Exception ex)
        {
            Volatile.Write(ref GravityAccess.Current,null);
            if(!gravityWarning) Report(ex);
            gravityWarning=true;
        }
    }

    private async Task<ImmutableArray<GravitySource>> SampleGravity(WorldPoint position,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) throw new InvalidOperationException("The scene has closed.");
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading)
            throw new InvalidOperationException("Server simulation unavailable.");
        var gravity=Session.SessionComponents.Components.OfType<IGravitySystem>().FirstOrDefault() ??
            throw new NotSupportedException("The current scene has no gravity service.");
        var point=new Vector3D(position.X,position.Y,position.Z);
        var samples=ImmutableArray.CreateBuilder<GravitySource>(gravitySources.Count);
        foreach(var (entity,generator) in gravitySources)
        {
            token.ThrowIfCancellationRequested();
            var kind=GravitySourceKind.Other;
            long? entityId=null;
            bool? working=null;
            foreach(var part in entity.Components)
            {
                if(part is VoxelPlanetComponent planet)
                {
                    kind=GravitySourceKind.Planet;
                    entityId=ClientAccess.Current?.Session.Planets.FirstOrDefault(p=>p.Id==planet.Id)?.EntityId;
                    break;
                }
                if(part is CubeBlockComponent block)
                {
                    kind=GravitySourceKind.Block;
                    if(ids.TryGetValue(block,out var id)) entityId=id;
                    if(block is FunctionalBlockComponent functional) working=functional.Working;
                    break;
                }
            }
            var field=gravity.GetGravityForGeneratorAtPoint(entity,point);
            var definition=generator.Definition;
            var types=definition.GeneratedGravityTypes?.GravityTypes;
            samples.Add(new(kind,entityId,definition.Guid,generator.GravityShape.ToString(),
                types is { IsDefaultOrEmpty:false } set ? set.Select(t=>t.Guid).ToImmutableArray() : [],
                new(field.X,field.Y,field.Z),working));
        }
        return samples.MoveToImmutable();
    }
}
