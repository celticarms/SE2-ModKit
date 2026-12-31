using System.Globalization;
using SE2ML;

internal sealed partial class Studio
{
    private readonly CurveEditor graph=new(){Bounds=new(16,266,408,182)};
    private AnimationTimeline? curve;
    private readonly Label sample=new(){Bounds=new(16,227,410,36)};
    private float Number(string key)=>float.Parse(inputs[key].Text,CultureInfo.InvariantCulture);
    private float[][] Boxes()=>string.IsNullOrWhiteSpace(inputs["Shapes"].Text)?[]:
        inputs["Shapes"].Text.Split(';').Select(row=>row.Split(',').Select(x=>float.Parse(x,CultureInfo.InvariantCulture)).ToArray()).ToArray();
    private float[][] HeadBoxes(){
        if(string.IsNullOrWhiteSpace(inputs["HeadShapes"].Text))return [];
        var rows=inputs["HeadShapes"].Text.Split(';').Select(r=>r.Split(',').Select(v=>float.Parse(v,CultureInfo.InvariantCulture)).ToArray()).ToArray();
        if(rows.Length>128 || rows.Any(row=>row.Length!=6 || row.Any(v=>!float.IsFinite(v)||Math.Abs(v)>10) || row.Skip(3).Any(v=>v<.025f)))
            throw new FormatException("Use up to 128 boxes, each x,y,z,width,height,depth in metres.");
        return rows;
    }
    private void ShowSample(double t,bool loop){
        if(curve==null)return;
        var key=curve.Sample(t,loop);
        view.Animating=true;view.Travel=key.Travel;view.Invalidate();
        sample.Text=$"{key.Seconds:0.00} s    ·    Z {key.Travel:0.00} m    ·    Light {key.Light:P0}";
    }
    private void AddDesignControls(){
        Tab("Stages");
        Choice("BlockType","Block type",["Production","Cargo","Battery","Conveyor","Timer","Hinge","Rotor","Piston"]);
        Field("CargoKg","Cargo limit (kg)","67200");
        Choice("Rig","Test setup",["Standalone","Powered","Build and destroy","Conveyor test","Battery load","Timer actions","Grind and weld","Collision and glow","Module swap","Impact test","Lights and motion","Production building","Physical machinery"]);
        Choice("AssemblyAt","Assembly ratio",["0.3","0.1","0.2","0.5333","0.7667"]);
        Field("Critical","Critical bands","3");
        Field("DamageTilt","Damage tilt (°)","4");
        Field("Shapes","Collider boxes","");
        page.Controls.Add(new Label{Bounds=new(16,y,414,95),Text="Critical bands 1–5, comma separated. Compound boxes use x,y,z,width,height,depth in metres separated by ; or leave blank for the shell. Powered needs top cargo port and both vertical mounts."});
        inputs["Shapes"].TextChanged+=(_,_)=>{
            try{view.Shapes=Boxes().Where(a=>a.Length==6&&a.All(float.IsFinite)).ToArray();}
            catch(FormatException){view.Shapes=[];}
            view.Invalidate();
        };
        inputs["Critical"].TextChanged+=(_,_)=>{
            view.Critical=inputs["Critical"].Text.Split(',').Select(x=>int.TryParse(x,out int n)?n:0).ToArray();
            view.Invalidate();
        };
        AddColliders();
        Tab("Motion");
        Field("JointRange","Travel / angle","0");
        Field("ShaftWidth","Shaft width (m)","0");
        Choice("JointPorts","Conveyor",["None","Small","Large"]);
        Choice("Sweep","Joint test",["Short stroke","Full stroke"]);
        page.Controls.Add(new Label{Bounds=new(16,y,408,202),Text="Use metres for piston travel and degrees for rotation. Zero selects automatic limits and shaft width. Four nested shaft sections need travel ≤ 3.6 × body height. A small port needs 0.5 m and a large port needs 1.5 m across both mounting faces. Full stroke drives out and back in an isolated test world."});
        Tab("Actuator");
        var preset=new Button{Bounds=new(16,y,408,36),Text="Apply 4 m Survival lift preset (300 plates)"};
        page.Controls.Add(preset);y+=49;
        preset.Click+=(_,_)=>TryAction(ApplyLiftPreset);
        Field("HeadShiftX","Head X shift (m)","0");
        Field("HeadShiftZ","Head Z shift (m)","0");
        Choice("Assembly","Test assembly",["Single","Pair","Lift","LiftRotor"]);
        Field("LoadPlates","Payload (plates)","0");
        Field("PressureMPa","Pressure (MPa)","0");
        Field("BoreMm","Bore (mm)","100");
        Field("RodMm","Rod (mm)","40");
        Field("FlowLpm","Flow (L/min)","300");
        Field("PumpKW","Lift pump (kW)","250");
        Field("ReservoirL","Lift tank (L)","100");
        Field("LiftCycles","Lift cycles","1");
        Field("TargetDegrees","Rotor target (deg)","60");
        Field("MaximumKg","Deck limit (kg)","20000");
        Field("DentMetres","Test dent (m)","0.04");
        Field("LeakAreaMm2","Test leak (mm²)","10");
        Field("ViewMs","Inspection pause (ms)","2500");
        Field("YieldMPa","Rod yield (MPa)","250");
        Field("ReferenceMPa","Stress range (MPa)","80");
        Field("FatigueCycles","Cycles at range","100000");
        Field("WearMetres","Rated travel (m)","50000");
        Choice("FaultTest","Repair + rupture tests",["Off","On"]);
        page.Controls.Add(new Label{Bounds=new(16,y,408,192),Text="Lift launches Quick Start Survival with two piston bases and one cargo deck. Use centered pivots, large ports, positive pressure and a 0.5 m high head. LiftRotor also spins a rotor on the deck. Flow is shared. Pair tests independent heads in Empty World."});
        Tab("Joint");
        Field("HeadName","Head name","Mechanical head");
        Field("HeadWidth","Head width (m)","3");
        Field("HeadHeight","Head height (m)","2.5");
        Field("HeadDepth","Head depth (m)","2.5");
        Field("HeadInset","Head inset (m)","0.04");
        Choice("HeadCollider","Head collision",["Box","Compound"]);
        Field("HeadShapes","Head boxes","");
        ((TextBox)inputs["HeadShapes"]).PlaceholderText="x,y,z,w,h,d; ...";
        var pose=new TrackBar{Bounds=new(16,y,406,45),Maximum=100,TickFrequency=10};
        var caption=new Label{Bounds=new(16,y+53,402,175)};
        page.Controls.AddRange([pose,caption]);
        void RefreshJoint(){
            view.Joint=inputs["BlockType"].Text;
            try{
                view.HeadSize=new(Number("HeadWidth"),Number("HeadHeight"),Number("HeadDepth"));
                view.HeadShift=new(Number("HeadShiftX"),0,Number("HeadShiftZ"));
                view.HeadInset=Number("HeadInset");
                view.HeadCompound=inputs["HeadCollider"].Text=="Compound";
                view.HeadBoxes=HeadBoxes();
                view.Phase=pose.Value/100f;
                view.Range=Number("JointRange");
                view.ShaftWidth=Number("ShaftWidth");
                view.PortWidth=inputs["JointPorts"].Text switch{"Large"=>1.5f,"Small"=>.5f,_=>0f};
                string value=view.Joint switch{
                    "Piston"=>$"{view.Phase*view.Span:0.00} m",
                    "Hinge"=>$"{view.Phase*view.Span:0}°",
                    "Rotor"=>$"{view.Phase*view.Span:0}°",
                    _=>"Select a joint on Stages"
                };
                caption.Text=$"Pose   {value}\n\nUse Generated body and Standalone. Base and head dimensions use 0.5 m steps from 0.5 to 10 m. The preview shows the moving envelope. Use Collision for head bounds. Compound boxes use x,y,z,w,h,d in metres. Blank uses a shell. See Motion for travel and ports.";
            }catch(FormatException){caption.Text="Enter head dimensions in metres.";view.HeadSize=default;}
            view.Invalidate();
        }
        foreach(string id in new[]{"BlockType","JointRange","ShaftWidth","JointPorts","HeadShiftX","HeadShiftZ","HeadWidth","HeadHeight","HeadDepth","HeadInset","HeadCollider","HeadShapes"})
            inputs[id].TextChanged+=(_,_)=>RefreshJoint();
        pose.ValueChanged+=(_,_)=>RefreshJoint();
        RefreshJoint();
        Tab("Power");
        Choice("BatteryCapacity","Capacity (MWh)",["4","1","2","3","5","6","7","8"]);
        Field("ChargeRate","Charge (kW)","9599");
        Field("DischargeRate","Discharge (kW)","9600");
        page.Controls.Add(new Label{Bounds=new(16,y,410,130),Text="Battery template only. Each MWh adds one power module and an interaction point. Default is 4 MWh. Choose a test setup on Stages. Build and destroy runs only in a new, standalone test world."});
        Tab("Timeline");
        Field("Timeline","Keyframes","");
        var scrub=new TrackBar{Bounds=new(16,124,410,46),Maximum=1000,TickFrequency=100};
        var play=new Button{Bounds=new(16,177,200,42),Text="Play / pause"};
        page.Controls.AddRange([scrub,play,sample,new Label{Bounds=new(16,65,418,55),Text="Seconds, Z metres, brightness   ·   Example\n0,0,0.2;1,1,1;3,0,0.2"},
            graph,new Label{Bounds=new(16,454,410,74),Text="Click to add, drag to adjust, right-click to remove. Edit duration above. The graph starts with a 3 s example."}]);
        graph.Changed=(text,t)=>{inputs["Timeline"].Text=text;ShowSample(t,false);scrub.Value=Math.Clamp((int)(1000*t/(curve?.Duration??3)),0,1000);};
        inputs["Timeline"].TextChanged+=(_,_)=>{
            motion.Checked=false;curve=null;sample.Text="";
            try{if(inputs["Timeline"].Text.Trim().Length>0)curve=AnimationTimeline.Parse(inputs["Timeline"].Text);}
            catch(Exception ex){sample.Text=ex.Message;}
            graph.SetCurve(curve);
        };
        scrub.Scroll+=(_,_)=>{motion.Checked=false;ShowSample((curve?.Duration??0)*scrub.Value/1000,false);};
        play.Click+=(_,_)=>motion.Checked=!motion.Checked;
    }
    private void ApplyLiftPreset()
    {
            foreach(var (key,value) in new Dictionary<string,string>{
                ["Name"]="CargoLift",["BlockName"]="Cargo lift",["HeadName"]="Lift head",["Mode"]="Generated",["BlockType"]="Piston",["Rig"]="Standalone",["Assembly"]="Lift",
                ["Width"]="1.5",["Height"]="2",["Depth"]="1.5",["Mounts"]="All",["Collider"]="Box",
                ["HeadWidth"]="1.5",["HeadHeight"]="0.5",["HeadDepth"]="1.5",["HeadCollider"]="Box",
                ["HeadShiftX"]="0",["HeadShiftZ"]="0",["JointPorts"]="Large",["Sweep"]="Full stroke",
                ["JointRange"]="4",["ShaftWidth"]="0.75",["BoreMm"]="100",["RodMm"]="40",
                ["PressureMPa"]="20",["FlowLpm"]="1200",["PumpKW"]="250",["ReservoirL"]="100",
                ["LoadPlates"]="300",["LiftCycles"]="10",["MaximumKg"]="20000",["TargetDegrees"]="60",["FaultTest"]="Off",["DentMetres"]="0.04",["LeakAreaMm2"]="10",["ViewMs"]="2500",["YieldMPa"]="250",["ReferenceMPa"]="80",["FatigueCycles"]="100000",["WearMetres"]="50000"
            })inputs[key].Text=value;
            status.Text="Lift preset applied. Choose a fresh project name before testing.";
    }
}
