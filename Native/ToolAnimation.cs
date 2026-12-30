using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.GameSystems.RigidAnimations;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Components;

namespace SE2ML.Native;

public sealed partial class ClientObserver
{
    private sealed record Origin(Vector3 Position,Quaternion Orientation);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Entity,Origin> toolOrigins=new();
    private static void ApplyToolPose(Entity root,RenderAccess.Target target)
    {
        var request=target.Tool;
        if(request==null ||
            root.TryGet<HierarchyComponent>()?.Children is not {Count:>0} parts)return;
        foreach(var part in parts){
            if(part.TryGet<InfiniteTranslationAnimationComponent>() is not {} translator ||
                translator.Definition.Guid!=request.Animation || part.TryGet<RigidBodyComponent>()!=null ||
                part.TryGet<HierarchyComponent>()?.Children is {Count:>0} ||
                !part.Data.TryGet(out InfiniteTranslationAnimationComponent.AnimationState state) ||
                !part.Data.TryGet(out RelativeTransform pose) || request.Travel>state.AnimationDistance)continue;
            if(request.Lifetime.IsCancellationRequested || Environment.TickCount64-request.Stamp>250){
                if(toolOrigins.TryGetValue(part,out var original)){
                    pose.Orientation=original.Orientation;
                    part.Data.Set(pose);
                }
                lock(target)if(ReferenceEquals(request,target.Tool)){target.Tool=null;target.AppliedTool=null;}
                return;
            }
            var axis=translator.Definition.Velocity.GetNormalized();
            bool forward=Vector3.Dot(axis,state.Direction)>0;
            float current=forward?state.AnimationDistance-state.DistanceLeft:state.DistanceLeft;
            if(!float.IsFinite(current))continue;
            if(!toolOrigins.TryGetValue(part,out var origin)){
                origin=new(pose.Position-axis*current,pose.Orientation);
                toolOrigins.Add(part,origin);
            }
            pose.Orientation=Quaternion.CreateFromAxisAngle(axis,(request.Degrees%360)*(MathF.PI/180))*origin.Orientation;
            pose.Position=origin.Position+axis*request.Travel;
            state.DistanceLeft=forward?state.AnimationDistance-request.Travel:request.Travel;
            part.Data.Set(state);
            part.Data.Set(pose);
            target.AppliedTool=request;
            return;
        }
    }
}
