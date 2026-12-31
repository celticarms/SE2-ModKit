namespace SE2ML;

/// <summary>Snapshot the connected piston and rotary joint graph, including parallel and branched links.</summary>
public sealed class MechanicalRig
{
    public AxisAssembly Assembly {get;}
    public IReadOnlyList<Block> Joints {get;}
    public IReadOnlyList<long> Grids {get;}
    public Block this[long id]=>Joints.Single(b=>b.Id==id);
    public MechanicalRig(Block root,Func<Block,bool>? include=null)
    {
        var api=root.Context;
        var edges=api.Blocks().Select(b=>(Joint:b.Id==root.Id?root:b,Link:api.GetConnection(b.Id)))
            .Where(e=>e.Link is {Attached:true,OtherGridId:not null,Kind:ConnectionKind.Piston or ConnectionKind.Hinge}
                && (include?.Invoke(e.Joint)??true)).ToArray();
        var visited=new HashSet<long>{root.Info.GridId};
        var joints=new Dictionary<long,Block>();
        int previous;
        do{
            previous=visited.Count;
            foreach(var e in edges){
                var link=e.Link!;
                if(!visited.Contains(link.GridId)&&!visited.Contains(link.OtherGridId!.Value))continue;
                visited.Add(link.GridId);visited.Add(link.OtherGridId!.Value);
                joints[e.Joint.Id]=e.Joint;
                if(joints.Count>16)throw new InvalidOperationException("Select at most 16 connected joints with the include filter.");
            }
        }while(previous!=visited.Count);
        Joints=Array.AsReadOnly(joints.Values.ToArray());
        Grids=Array.AsReadOnly(visited.ToArray());
        Assembly=new AxisAssembly(Joints.ToArray());
    }
}

/// <summary>Map an end-effector target in local metres to a coordinated joint command.</summary>
public sealed class RobotArm
{
    readonly Func<WorldPoint,AxisTarget[]> solve;
    public RobotArm(Func<WorldPoint,AxisTarget[]> inverse)=>solve=inverse??throw new ArgumentNullException(nameof(inverse));
    public AxisTarget[] Reach(WorldPoint point)=>solve(point);
    public static RobotArm Planar(MachineAxis shoulder,MachineAxis elbow,double first,double second,bool reverse=false)=>
        new(p=>{
            if(p.Z!=0)throw new ArgumentException("Use the local XY plane.");
            var pose=Kinematics.SolveArm(first,second,p.X,p.Y,reverse);
            return [shoulder.At(pose.Shoulder),elbow.At(pose.Elbow)];
        });
    /// <summary>Two parallel rotary axes in local XY plus an independent Z slide in metres.</summary>
    public static RobotArm Scara(MachineAxis shoulder,MachineAxis elbow,MachineAxis slide,
        double first,double second,double travel,bool reverse=false)
    {
        if(!(double.IsFinite(travel)&&travel>0))throw new ArgumentOutOfRangeException(nameof(travel));
        return new(p=>{
            if(!(p.Z>=0 && p.Z<=travel))throw new ArgumentOutOfRangeException(nameof(p));
            var pose=Kinematics.SolveArm(first,second,p.X,p.Y,reverse);
            return [shoulder.At(pose.Shoulder),elbow.At(pose.Elbow),slide.At(p.Z)];
        });
    }

    public static RobotArm LiftTurn(MachineAxis turn,double radius,double travel,params MachineAxis[] lifts)
    {
        if(lifts.Length==0)throw new ArgumentException("Missing lift");
        var axes=lifts.ToArray();
        return new(p=>{
            var pose=Kinematics.SolveLift(radius,travel,p.X,p.Y,p.Z);
            return axes.Select(a=>a.At(pose.Height)).Append(turn.At(pose.Angle)).ToArray();
        });
    }
}
