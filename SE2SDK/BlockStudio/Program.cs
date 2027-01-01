using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text.Json;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if(args.Length==2 && args[0]=="--check-graph"){NodeEditor.Check(args[1]);return;}
        if(args.Length==2 && args[0]=="--check-route"){RouteEditor.Check(args[1]);return;}
        using var studio=new Studio();
        if(args.Length==2 && args[0]=="--settings")studio.LoadSettings(args[1]);
        if(args.Length==2 && args[0]=="--mesh"){studio.LoadMesh(args[1]);Application.Run(studio);return;}
        if(args.Contains("--check")) { studio.Check(); return; }
        Application.Run(studio);
    }
}

internal sealed partial class Studio : Form
{
    private readonly Color ink=Color.FromArgb(224,237,246), accent=Color.FromArgb(77,219,191);
    private readonly Dictionary<string,Control> inputs=new();
    private readonly TabControl tabs=new(){Multiline=true,Bounds=new(24,74,460,474)};
    private readonly Preview view=new(){Bounds=new(504,110,432,392)};
    private readonly Label status=new(){Bounds=new(24,564,700,64)};
    private readonly Button build=new(){Text="Build project",Bounds=new(750,563,186,46),FlatStyle=FlatStyle.Flat};
    private readonly string root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
    private TabPage page=null!;
    private int y;
    private SE2ML.MachineWaypoint[] waypoints=[];
    private SE2ML.ControlGraph? machineGraph;
    private bool busy;
    private readonly Button test=new(){Text="Test in SE2",Bounds=new(600,563,140,46)};
    private readonly Label hint=new(){Bounds=new(506,506,435,55)};
    private string ExportLayout()=>view.ExportLayout(inputs["Mounts"].Text,Number("AssemblyAt"),inputs["Critical"].Text.Split(',').Select(int.Parse).ToArray(),Number("DamageTilt"),Boxes());
    private void UpdateHint(){
        if(view.BoxEdit){hint.Text="Drag to reposition   ·   Shift + drag to resize\n5 cm grid   ·   Select a box from the list";return;}
        if(view.Mesh!=null){hint.Text="FBX   ·   Drag to orbit   ·   Scroll to zoom";return;}
        if(view.AnchorEdit){hint.Text="Drag tool anchor   ·   "+Preview.Faces[view.Selected]+" plane";return;}
        var uv=view.Ports[view.Selected].ElementAtOrDefault(view.Slot)?.UV??default;
        hint.Text=view.Editing?$"Drag {Preview.Faces[view.Selected]} port   ·   U {uv.X}   V {uv.Y} m":$"Drag to orbit   ·   Scroll to zoom   ·   {view.SizeM.X} × {view.SizeM.Y} × {view.SizeM.Z} m\n{(view.Compound?"Compound":view.Convex?"Convex bounds":"Box collider")}   ·   Inset {view.Inset*100:0} cm";
    }
    public Studio()
    {
        Text="SE2SDK  •  Block Studio 0.35.10";
        Font=new Font("Segoe UI",10);
        BackColor=Color.FromArgb(15,24,35);
        ForeColor=ink;
        ClientSize=new(960,640);
        FormBorderStyle=FormBorderStyle.FixedSingle;
        MaximizeBox=false;
        StartPosition=FormStartPosition.CenterScreen;
        var title=new Label{Text="Block Studio",Font=new Font("Segoe UI Semibold",21),Bounds=new(22,14,340,48)};
        var sub=new Label{Text="SE2SDK   /   BLOCK DESIGN",ForeColor=accent,Bounds=new(580,29,354,30),TextAlign=ContentAlignment.TopRight};
        Controls.AddRange([title,sub,tabs,view,status,build]);
        var route=new Button{Text="Machinery editor",Bounds=new(340,21,190,36),FlatStyle=FlatStyle.Flat,ForeColor=accent};
        Controls.Add(route);
        var nodes=new Button{Text="Node editor",Bounds=new(550,21,145,36),FlatStyle=FlatStyle.Flat,ForeColor=accent};
        sub.Left=704;sub.Width=230;sub.Text="SE2SDK   /   DESIGN";
        Controls.Add(nodes);
        nodes.Click+=(_,_)=>{
            if(busy)return;
            using var editor=new NodeEditor(machineGraph);
            if(editor.ShowDialog(this)==DialogResult.OK){
                machineGraph=editor.Graph;
                nodes.Text=machineGraph==null?"Node editor":$"Flow · {machineGraph.Nodes.Length} nodes";
            }
        };
        route.Click+=(_,_)=>{
            if(busy)return;
            using var editor=new RouteEditor(waypoints);
            if(editor.ShowDialog(this)==DialogResult.OK){
                waypoints=editor.Route;
                route.Text=waypoints.Length==0?"Machinery editor":$"Route · {waypoints.Length} targets";
            }
        };
        build.BackColor=accent;build.ForeColor=BackColor;
        var stage=new ComboBox{Bounds=new(504,74,432,32),DropDownStyle=ComboBoxStyle.DropDownList};
        stage.Items.AddRange(["Frame   /   0%","Assembly","Complete   /   100%","Damaged","Fracture groups"]);
        stage.SelectedIndexChanged+=(_,_)=>{view.Stage=stage.SelectedIndex;view.Invalidate();};
        stage.SelectedIndex=2;
        Controls.Add(stage);
        status.Width=565;Controls.AddRange([test,hint]);view.Changed=UpdateHint;UpdateHint();
        Tab("Machine");
        Field("Name","Project ID","AlloyPress");
        Field("BlockName","Block name","Alloy press");
        Field("ItemName","Output","Pressed alloy");
        Field("InputPlates","Plates / batch","2");
        Field("Ingredients","Inputs override","");
        ((TextBox)inputs["Ingredients"]).PlaceholderText="SteelPlate=2,Wire=1";
        Field("OutputCount","Units / batch","1");
        Field("Seconds","Seconds / batch","5");
        Field("PowerKW","Power (kW)","800");
        Field("AnimationSpeed","Motion speed","0.5");
        Field("AnimationDistance","Travel","1.65");
        Tab("Appearance");
        var mode=Choice("Mode","Body",["Generated","Installed assembler","Import FBX set"]);
        var tint=Choice("Accent","Trim",["PaintedMetalYellow","GratingMetallic"]);
        tint.SelectedIndexChanged+=(_,_)=>{view.Gold=tint.SelectedIndex==0;view.Invalidate();};
        Field("BodyFolder","FBX + HKT folder","",1);
        Field("ModelFolder","Moving tool folder","",1);
        Field("EffectWav","Loop effect","",2);
        Field("UseSound","Native use event","");
        Field("DestroyedSound","Destruction event","");

        Field("TrimTexture","Trim RGB PNG","",4);
        Tab("FBX");AddFbxControls();
        Tab("Layout");
        Field("Width","Width (m)","2.5");Field("Height","Height (m)","5");Field("Depth","Depth (m)","5");
        var inset=new TrackBar{Minimum=0,Maximum=12,Value=1,Bounds=new(166,y,263,40)};
        LabelFor("Inset (cm)");page.Controls.Add(inset);y+=49;
        var hidden=new TextBox{Text="1"};inputs["Inset"]=hidden;
        inset.ValueChanged+=(_,_)=>hidden.Text=inset.Value.ToString();
        hidden.TextChanged+=(_,_)=>{if(int.TryParse(hidden.Text,out int n)&&n>=0&&n<=12){inset.Value=n;view.Inset=n/100f;view.Invalidate();UpdateHint();}};
        Field("Mounts","Mount faces","All");
        Field("TrimMaterial","PBR definition","",5);
        var hull=Choice("Collider","Collision",["Box","Convex","Compound"]);
        hull.SelectedIndexChanged+=(_,_)=>{view.Compound=hull.SelectedIndex==2;view.Convex=hull.SelectedIndex==1;view.Invalidate();UpdateHint();};
        page.Controls.Add(new Label{Bounds=new(16,y,420,70),Text="Convex fits the outside of the generated body. The dotted outline shows its bounds."});
        Tab("Ports");
        var port=Choice("Face","Conveyor face",Preview.Faces);
        var edit=new CheckBox{Text="Drag port on selected face",Bounds=new(166,y,270,30)};
        page.Controls.Add(edit);y+=49;
        port.SelectedIndexChanged+=(_,_)=>{view.Selected=port.SelectedIndex;view.Invalidate();UpdateHint();};
        edit.CheckedChanged+=(_,_)=>{view.Editing=edit.Checked||pin.Checked;view.Invalidate();UpdateHint();};
        foreach(var key in new[]{"Width","Height","Depth"})inputs[key].TextChanged+=(_,_)=>{
            float Dim(string k)=>float.TryParse(inputs[k].Text,System.Globalization.CultureInfo.InvariantCulture,out var d)&&d>=.5f&&d<=10&&d*2%1==0?d:float.NaN;
            var size=new System.Numerics.Vector3(Dim("Width"),Dim("Height"),Dim("Depth"));
            if(float.IsFinite(size.Length())){view.SizeM=size;view.Fit();UpdateHint();}
        };
        ConfigurePorts(port,edit);
        Tab("Tool");
        Field("AnchorX","Anchor X (m)","");Field("AnchorY","Anchor Y (m)","");Field("AnchorZ","Anchor Z (m)","");
        page.Controls.Add(new Label{Text="Set all three coordinates from the body centre. The pink dot shows the moving tool attachment. Leave all three blank to scale the assembler anchor.",Bounds=new(14,y,417,78)});
        foreach(var key in new[]{"AnchorX","AnchorY","AnchorZ"})inputs[key].TextChanged+=(_,_)=>{
            float A(string k)=>float.TryParse(inputs[k].Text,System.Globalization.CultureInfo.InvariantCulture,out var x)?x:float.NaN;
            var v=new System.Numerics.Vector3(A("AnchorX"),A("AnchorY"),A("AnchorZ"));
            view.ToolAnchor=float.IsFinite(v.Length())?v:null;view.Invalidate();
        };
        AddMotionControls(edit);
        AddDesignControls();
        Tab("Paths");
        Field("GameDir","Game2 folder",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),@"Steam\steamapps\common\SpaceEngineers2\Game2"),1);
        Field("Sdk","Keen Mod SDK","",1);
        Field("Blender","Blender 5.1",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Blender Foundation\Blender 5.1\blender.exe"),3);
        Field("Destination","Output parent",Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),1);
        var save=new Button{Text="Save settings",Bounds=new(16,y+10,180,42)};
        var load=new Button{Text="Load settings",Bounds=new(215,y+10,180,42)};
        page.Controls.AddRange([save,load]);
        save.Click+=(_,_)=>TryAction(()=>{
            using var d=new SaveFileDialog{Filter="Block settings|*.json"};
            if(d.ShowDialog()!=DialogResult.OK)return;
            var values=inputs.ToDictionary(x=>x.Key,x=>x.Value.Text);values["Layout"]=ExportLayout();
            File.WriteAllText(d.FileName,JsonSerializer.Serialize(values));
        });
        load.Click+=(_,_)=>TryAction(()=>{
            using var d=new OpenFileDialog{Filter="Block settings|*.json"};
            if(d.ShowDialog()!=DialogResult.OK)return;
            LoadSettings(d.FileName);
        });
        status.Text="Choose your Keen SDK and output folder on the Paths tab.";
        test.Click+=async (_,_)=>await Build(mode.SelectedIndex,true);
        tabs.SelectedIndexChanged+=(_,_)=>{
            if(tabs.SelectedTab?.Text!="FBX")view.Mesh=null;
            if(tabs.SelectedTab?.Text!="Tool")pin.Checked=false;
            if(tabs.SelectedTab?.Text is not ("Tool" or "Timeline")){motion.Checked=false;view.Animating=false;view.Travel=0;}
            if(tabs.SelectedTab?.Text!="Ports")edit.Checked=false;
            UpdateHint();view.Invalidate();
        };
        build.Click+=async (_,_)=>await Build(mode.SelectedIndex);
        FormClosing+=(_,e)=>{if(busy){status.Text="Build in progress. Close after the builder exits.";e.Cancel=true;}};
    }
    internal void LoadSettings(string path)=>TryAction(()=>{
            var settings=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(path));
            foreach(var (key,val) in settings??new()) if(inputs.TryGetValue(key,out var c)&&key!="Blender") c.Text=val;
            if(settings?.TryGetValue("Layout",out string? raw)==true){
                using var json=JsonDocument.Parse(raw);
                RestorePorts(json.RootElement);view.Fit();UpdateHint();
            }
            status.Text="Loaded "+Path.GetFileName(path);
    });
    private void TryAction(Action a){try{a();}catch(Exception e){status.Text=e.Message;}}
    private void Tab(string title)
    {
        page=new(title){AutoScroll=true,BackColor=Color.FromArgb(30,43,58),ForeColor=ink};
        tabs.TabPages.Add(page);y=18;
    }
    private void LabelFor(string text)=>page.Controls.Add(new Label{Text=text,Bounds=new(13,y+3,153,28)});
    private ComboBox Choice(string id,string label,string[] values)
    {
        LabelFor(label);
        var box=new ComboBox{Bounds=new(166,y,265,30),DropDownStyle=ComboBoxStyle.DropDownList};
        box.Items.AddRange(values);box.SelectedIndex=0;page.Controls.Add(box);inputs[id]=box;y+=49;return box;
    }
    private void Field(string id,string label,string value,int picker=0)
    {
        LabelFor(label);
        var box=new TextBox{Text=value,Bounds=new(166,y,picker==0?265:219,30)};
        inputs[id]=box;page.Controls.Add(box);
        if(picker!=0)
        {
            var b=new Button{Text="…",Bounds=new(390,y-2,40,30)};
            page.Controls.Add(b);
            b.Click+=(_,_)=>{
                if(picker==1){using var d=new FolderBrowserDialog();if(d.ShowDialog()==DialogResult.OK)box.Text=d.SelectedPath;}
                else {using var d=new OpenFileDialog{Filter=picker==6?"FBX mesh|*.fbx":picker==4?"Color texture|*.png":picker==5?"PBR material|*.def":picker==2?"PCM sound|*.wav":"Blender|blender.exe"};if(d.ShowDialog()==DialogResult.OK)box.Text=d.FileName;}
            };
        }
        y+=49;
    }
    private async Task Build(int mode,bool launch=false)
    {
        if(busy)return;
        using var temp=new TempLayout();
        using var headFile=new TempLayout();
        using var routeFile=new TempLayout();
        using var graphFile=new TempLayout();
        try
        {
            busy=true;test.Enabled=build.Enabled=tabs.Enabled=false;
            string Value(string k)=>inputs[k].Text.Trim();
            if(!Directory.Exists(Value("Sdk")) || !Directory.Exists(Value("GameDir")) || !Directory.Exists(Value("Destination")))
                throw new IOException("Set Game2, Mod SDK and output folders in Paths.");
            if(mode==2 && !Directory.Exists(Value("BodyFolder")))throw new IOException("Choose a body asset folder.");
            var start=new ProcessStartInfo("pwsh"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,WorkingDirectory=root};
            foreach(var arg in new[]{"-NoProfile","-File",Path.Combine(root,"New-SE2Content.ps1")})start.ArgumentList.Add(arg);
            if(launch && Process.GetProcessesByName("SpaceEngineers2").Length>0)throw new InvalidOperationException("Exit SE2 before testing.");
            if(mode==0){
                float minSize=Value("BlockType") is "Hinge" or "Rotor" or "Piston"?.5f:2.5f;
                foreach(var k in new[]{"Width","Height","Depth"})
                    if(!float.TryParse(Value(k),System.Globalization.CultureInfo.InvariantCulture,out var d)||!float.IsFinite(d)||d<minSize||d>10||d*2%1!=0)
                        throw new ArgumentException(k+$" must be {minSize} to 10 m in half-metre steps.");
                if(new[]{"AnchorX","AnchorY","AnchorZ"}.Any(k=>Value(k)!="") && view.ToolAnchor==null)
                    throw new ArgumentException("Supply three finite tool coordinates or leave all blank.");
                if(Value("BlockType") is "Rotor" or "Piston" or "Hinge"){
                    File.WriteAllText(headFile.FileName,JsonSerializer.Serialize(new{
                        Width=Number("HeadWidth"),Height=Number("HeadHeight"),Depth=Number("HeadDepth"),
                        Inset=Number("HeadInset"),Collider=Value("HeadCollider"),Shapes=Value("HeadCollider")=="Compound"?HeadBoxes():Array.Empty<float[]>(),Mounts="Up"
                    }));
                    start.ArgumentList.Add("-HeadLayoutFile");start.ArgumentList.Add(headFile.FileName);
                }
                File.WriteAllText(temp.FileName,ExportLayout());
                start.ArgumentList.Add("-CustomBody");start.ArgumentList.Add("-LayoutFile");start.ArgumentList.Add(temp.FileName);
            }
            if(launch && Value("Rig")=="Build and destroy"){
                if(MessageBox.Show(this,"Build and damage the new test block until destroyed in a fresh Empty World?","Destructive test",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
                start.ArgumentList.Add("-ExerciseBlock");
            }
            if(launch && Value("Rig")=="Conveyor test")start.ArgumentList.Add("-ConveyorTest");
            if(launch && Value("Rig")=="Module swap")start.ArgumentList.Add("-ModuleTest");
            if(launch && Value("Rig")=="Impact test")start.ArgumentList.Add("-ImpactTest");
            if(launch && Value("Rig")=="Lights and motion")start.ArgumentList.Add("-SignalTest");
            if(launch && Value("Rig")=="Physical machinery")start.ArgumentList.Add("-MachineryTest");
            if(launch && Value("Rig")=="Production building")start.ArgumentList.Add("-BuildingTest");
            if(launch && Value("Rig")=="Battery load")start.ArgumentList.Add("-BatteryLoad");
            if(launch && Value("Rig")=="Timer actions")start.ArgumentList.Add("-TimerTest");
            if(launch && Value("Rig")=="Grind and weld")start.ArgumentList.Add("-ToolTest");
            if(launch && Value("Rig")=="Collision and glow")start.ArgumentList.Add("-GlowTest");
            if(launch && Value("Rig")=="Powered")start.ArgumentList.Add("-PoweredRig");
            if(machineGraph!=null){
                if(Value("Assembly")!="LiftRotor"||Value("BlockType")!="Piston"||Value("FaultTest")!="On"||
                   Number("JointRange")<1||Math.Abs(Number("TargetDegrees"))<30||Value("Sweep")!="Full stroke")
                    throw new ArgumentException("Flow requires LiftRotor, full stroke, FaultTest On, travel ≥1 m and turn ≥30°.");
                File.WriteAllText(graphFile.FileName,JsonSerializer.Serialize(machineGraph));
                start.ArgumentList.Add("-GraphFile");start.ArgumentList.Add(graphFile.FileName);
            }
            if(waypoints.Length!=0){
                if(Value("Assembly")!="LiftRotor" || Value("BlockType")!="Piston" || Value("FaultTest")!="On" ||
                   Number("JointRange")<1 || Math.Abs(Number("TargetDegrees"))<6)
                    throw new ArgumentException("Route requires LiftRotor, FaultTest On, travel ≥1 m and turn ≥6°.");
                foreach(var point in waypoints)
                    if(Math.Abs(point.Resolve(Number("JointRange")).Angle)>Math.Abs(Number("TargetDegrees"))*Math.PI/180+1e-6)
                        throw new ArgumentException("Route exceeds configured turn.");
                File.WriteAllText(routeFile.FileName,JsonSerializer.Serialize(waypoints));
                start.ArgumentList.Add("-RouteFile");start.ArgumentList.Add(routeFile.FileName);
            }
            if(launch)start.ArgumentList.Add("-TestInGame");
            foreach(var (id,c) in inputs)
            {
                if(id is "HeadShiftX" or "HeadShiftZ" or "Assembly" or "LoadPlates" or "PressureMPa" or "BoreMm" or "RodMm" or "FlowLpm" or "PumpKW" or "ReservoirL" or "LiftCycles" or "TargetDegrees" or "MaximumKg" or "FaultTest" or "DentMetres" or "LeakAreaMm2" or "ViewMs" or "YieldMPa" or "ReferenceMPa" or "FatigueCycles" or "WearMetres"){
                    if(Value("BlockType") is not ("Hinge" or "Piston" or "Rotor"))continue;
                    if(Value("BlockType")!="Piston" && id is ("PressureMPa" or "BoreMm" or "RodMm" or "FlowLpm" or "PumpKW" or "ReservoirL" or "LiftCycles" or "TargetDegrees" or "MaximumKg" or "FaultTest" or "DentMetres" or "LeakAreaMm2" or "ViewMs" or "YieldMPa" or "ReferenceMPa" or "FatigueCycles" or "WearMetres"))continue;
                    start.ArgumentList.Add("-"+id);
                    start.ArgumentList.Add(Value(id));
                    continue;
                }
                if(id is "Sweep" or "JointPorts" or "JointRange" or "ShaftWidth"){
                    if(Value("BlockType") is not ("Hinge" or "Piston" or "Rotor"))continue;
                    if(id=="ShaftWidth" && Value("BlockType")!="Piston")continue;
                    if(id=="Sweep"){
                        if(Value(id)=="Full stroke")start.ArgumentList.Add("-FullStroke");
                        continue;
                    }
                }
                if(id=="ItemName" && Value("BlockType") is ("Hinge" or "Piston" or "Rotor")){
                    start.ArgumentList.Add("-ItemName");start.ArgumentList.Add(Value("HeadName"));continue;
                }
                if(id.StartsWith("Head",StringComparison.Ordinal))continue;
                if(id is "Rig" or "AssemblyAt" or "Critical" or "DamageTilt" or "PortSize" or "Shapes")continue;
                if((id is "Timeline" or "Ingredients") && string.IsNullOrWhiteSpace(c.Text))continue;
                if(id is "PreviewFile" or "Collider")continue;
                if(id is "AnchorX" or "AnchorY" or "AnchorZ")continue;
                if(id is "Width" or "Height" or "Depth" or "Inset" or "Mounts" or "Face")continue;
                if((id is "TrimTexture" or "TrimMaterial")&&(mode!=0||string.IsNullOrWhiteSpace(c.Text)))continue;
                if(id=="Mode" || id=="BodyFolder"&&mode!=2 || id=="Blender"&&mode!=0)continue;
                if(string.IsNullOrWhiteSpace(c.Text))
                {
                    if(id is "ModelFolder" or "EffectWav" or "UseSound" or "DestroyedSound")continue;
                    throw new ArgumentException("Enter "+id);
                }
                start.ArgumentList.Add("-"+id);
                start.ArgumentList.Add(id=="BatteryCapacity"?(int.Parse(Value(id))*3600000).ToString(System.Globalization.CultureInfo.InvariantCulture):Value(id));
            }
            status.Text="Building geometry, definitions and caches…";
            using var p=Process.Start(start)!;
            var output=p.StandardOutput.ReadToEndAsync();
            var errors=p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            string message=await errors;
            if(p.ExitCode!=0)throw new Exception(message+"\n"+await output);
            status.Text=(launch?"Launched SE2 with ":"Created ")+Path.Combine(Value("Destination"),Value("Name"));
        }
        catch(Exception ex){status.Text="Build stopped. Check paths and project logs.";MessageBox.Show(this,ex.Message,"Block Studio");}
        finally{test.Enabled=build.Enabled=tabs.Enabled=true;busy=false;}
    }
    private sealed class TempLayout:IDisposable{
        internal readonly string FileName=Path.GetTempFileName();
        public void Dispose()=>File.Delete(FileName);
    }
    internal void Check()
    {
        NodeEditor.Check(null);
        RouteEditor.Check(null);
        if(!File.Exists(Path.Combine(root,"New-SE2Content.ps1")))throw new IOException("Missing generator");
        inputs["Width"].Text="3";inputs["Height"].Text="5.5";inputs["Depth"].Text="4";
        inputs["Inset"].Text="6";
        view.Editing=true;
        for(int face=0;face<6;face++){
            view.Selected=face;
            view.MovePort(new Point(-1000,1000));
            using var data=JsonDocument.Parse(ExportLayout());
            var uv=data.RootElement.GetProperty("PortList")[face];
            if(uv.GetProperty("U").GetSingle()!=(face is 2 or 3?-1.25f:-.75f)||uv.GetProperty("V").GetSingle()!=(face>=4?-1.25f:-2f))
                throw new Exception("Port bounds mismatch");
        }
        view.Editing=false;
        view.Ports[2].Clear();
        if(!view.TryAdd(0))throw new Exception("Second port did not fit");
        if(!view.TryAdd(0,.5f))throw new Exception("Third port did not fit");
        inputs["Timeline"].Text="0,0,0;1,1,1;3,0,0";
        ShowSample(2,false);
        if(view.Travel!=.5f || curve!.Sample(4).Light!=1)throw new Exception("Timeline error");
        graph.Edit(200,45,false);
        if(curve?.Keys.Count!=4)throw new Exception("Graph insertion failed");
        graph.Edit(220,53,false,true);
        if(curve.Keys[2].Travel!=2.5f || view.Travel!=2.5f)throw new Exception("Graph drag failed");
        graph.Edit(220,132,false);
        if(curve.Keys[2].Light!=.5f || curve.Keys[2].Travel!=2.5f)throw new Exception("Light edit changed motion");
        using(var frame=new Bitmap(graph.Width,graph.Height))graph.DrawToBitmap(frame,graph.ClientRectangle);
        graph.Edit(220,45,true);
        if(curve?.Keys.Count!=3)throw new Exception("Graph removal failed");
        using var saved=JsonDocument.Parse(ExportLayout());
        view.Ports[0].Clear();
        RestorePorts(saved.RootElement);
        if(view.Ports[2].Count!=0||view.Ports[0].Count!=3)throw new Exception("Port layout restore failed");
        view.AnchorEdit=true;view.Selected=0;view.MovePort(new Point(216,196));
        if(view.ToolAnchor is not {X:0,Y:0})throw new Exception("Attachment drag failed");
        view.AnchorEdit=false;
        inputs["Collider"].Text="Compound";
        view.Shapes=view.ShellBoxes();
        if(view.Shapes.Length!=7)throw new Exception("Missing shell geometry");
        float[] initial=[0,0,0,.5f,.5f,.5f];
        var testBox=initial.ToArray();
        view.EditBox(testBox,initial,0,3,-5,false);
        if(testBox[0]!=1.25f||testBox[1]!=-2.5f)throw new Exception("Collider drag escaped envelope");
        view.EditBox(testBox,initial,4,3,4,true);
        if(testBox[3]!=3||testBox[5]!=4)throw new Exception("Collider resize failed");
        view.BoxEdit=true;view.ActiveBox=0;
        using var bitmap=new Bitmap(view.Width,view.Height);
        view.DrawToBitmap(bitmap,view.ClientRectangle);view.BoxEdit=false;
        inputs["HeadCollider"].Text="Compound";
        inputs["HeadShapes"].Text="0,0,0,2,1,1";
        view.Editing=false;view.Collision=true;
        foreach(string type in new[]{"Hinge","Rotor","Piston"}){
            inputs["BlockType"].Text=type;
            var headSize=view.HeadSize;
            if(view.Joint!=type || headSize.X!=3 || view.HeadBoxes.Length!=1)throw new Exception("Joint preview binding failed");
            view.Phase=.5f;view.DrawToBitmap(bitmap,view.ClientRectangle);
        }
        inputs["HeadCollider"].Text="Box";
        foreach(string field in new[]{"Width","Depth","Height","HeadWidth","HeadDepth","HeadHeight"})inputs[field].Text="0.5";
        inputs["JointRange"].Text="1.5";inputs["ShaftWidth"].Text="0.3";inputs["JointPorts"].Text="Small";
        inputs["HeadShiftZ"].Text="0.125";
        var shift=view.HeadShift;
        if(shift.Z!=.125f)throw new Exception("Head offset mismatch");
        if(view.Span!=1.5f || view.PortWidth!=.5f || view.ShaftWidth!=.3f)throw new Exception("Compact joint control mismatch");
        view.Phase=1;view.DrawToBitmap(bitmap,view.ClientRectangle);
        ApplyLiftPreset();
        var presetSize=view.HeadSize;
        if(view.Joint!="Piston" || view.Span!=4 || presetSize.Y!=.5f || inputs["Assembly"].Text!="Lift" ||
           inputs["LiftCycles"].Text!="10")throw new Exception("Lift preset mismatch");
        inputs["BlockType"].Text="Production";
        for(int i=0;i<5;i++){view.Stage=i;view.DrawToBitmap(bitmap,view.ClientRectangle);}
    }
}
