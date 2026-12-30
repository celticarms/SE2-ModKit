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
    private void ShowSample(double t,bool loop){
        if(curve==null)return;
        var key=curve.Sample(t,loop);
        view.Animating=true;view.Travel=key.Travel;view.Invalidate();
        sample.Text=$"{key.Seconds:0.00} s    ·    Z {key.Travel:0.00} m    ·    Light {key.Light:P0}";
    }
    private void AddDesignControls(){
        Tab("Stages");
        Choice("BlockType","Block type",["Production","Cargo","Battery","Conveyor","Timer"]);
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
}
