using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Permissions;
using Keen.Game2.Simulation.WorldObjects.BoneStorage;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    readonly Dictionary<long,(float Distance,Vector3 Offset)> appliedDents=[];
    async Task<DeformationReading> ChangeShape(long id,long player,float? offset,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS())await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(!scene.IsCurrentThreadDCS() || closed || Session.IsUnloading || handlingDamage || changingConstruction ||
            ClientAccess.Current?.Session is not {LocalOnly:true,IsServer:true,IsDedicated:false} session ||
            session.LocalPlayerId!=player || !damageTargets.TryGetValue(id,out var block) || block.IsDestroyed)
            throw new InvalidOperationException("Block unavailable.");
        var grid=block.Grid.Entity;
        var viewer=LocalIdentity();
        if(!viewer.IsValid() || (long)viewer!=player || grid.TryGet<OwnershipComponent>()?.Owner!=viewer ||
           Session.SessionComponents.TryGet<PermissionsSessionComponent>()?.CanPlaceBlock(grid,viewer)!=true ||
           permissionBlocks.ContainsKey(id) && !MayUseUnrestricted(id,player) ||
           grid.TryGet<BoneStorageComponent>() is not {} bones)
            throw new InvalidOperationException("Requires owned deformable grid and build permission.");
        var box=block.LocalBounds;
        Vector3 Offset()=>bones.GetDeformedCentroidOffset(box,1f);
        float Read()=>Offset().Length();
        var margin=new Vector3(.25f);
        var interior=new BoundingBox(box.Min+margin,box.Max-margin);
        float before=Read();
        if(offset==null)return new(before,before){HitPoints=block.AbsoluteHealth};
        if(offset==0){
            if(appliedDents.Remove(id,out var dent) && (dent.Offset-Offset()).Length()<.000001f){
                DeformationsHelper.DeformBonesInBoxInGivenDirection(interior,bones,new Vector3(0,dent.Distance,0));
            }else DeformationsHelper.ResetDeformationForBlock(block);
        }
        else{
            if(box.Size.X<=.5f || box.Size.Y<=.5f || box.Size.Z<=.5f || !float.IsFinite(before) || before>.00001f)
                throw new InvalidOperationException("Insufficient interior or existing deformation.");
            DeformationsHelper.DeformBonesInBoxInGivenDirection(interior,bones,
                new Vector3(0,-offset.Value,0));
            appliedDents[id]=(offset.Value,Offset());
        }
        return new(before,Read()){HitPoints=block.AbsoluteHealth};
    }
}
