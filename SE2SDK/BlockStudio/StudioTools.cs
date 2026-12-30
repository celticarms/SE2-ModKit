using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.Json;

internal sealed partial class Studio
{
    private readonly CheckBox pin=new(){Text="Drag anchor on preview",Bounds=new(16,250,210,32)};
    private readonly CheckBox motion=new(){Text="Play tool motion",Bounds=new(16,302,180,32)};
    private readonly ComboBox slots=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    private readonly System.Windows.Forms.Timer clock=new(){Interval=33};
    private bool syncing;

    private void ConfigurePorts(ComboBox face,CheckBox edit){
        LabelFor("Active ports");
        slots.Bounds=new(166,y,265,28);page.Controls.Add(slots);y+=48;
        var size=Choice("PortSize","New port size",["1.5 m","0.5 m"]);
        var add=new Button{Text="Add port",Bounds=new(16,y,197,40)};
        var remove=new Button{Text="Remove selected",Bounds=new(222,y,213,40)};
        var note=new Label{Bounds=new(16,y+53,414,140),Text="Drag the selected port on its face. Leave room for both openings on either axis."};
        page.Controls.AddRange([add,remove,note]);
        slots.SelectedIndexChanged+=(_,_)=>{
            if(syncing)return;
            view.Slot=slots.SelectedIndex;view.Invalidate();UpdateHint();
        };
        face.SelectedIndexChanged+=(_,_)=>SyncSlots();
        add.Click+=(_,_)=>{
            int i=view.Selected;
            if(!view.TryAdd(i,size.SelectedIndex==0?1.5f:.5f)){note.Text="No free position. Move existing ports or enlarge this face.";return;}
            SyncSlots();edit.Checked=true;
        };
        remove.Click+=(_,_)=>{
            int i=view.Selected;
            if(view.Slot>=0)view.Ports[i].RemoveAt(view.Slot);
            SyncSlots();
        };
        SyncSlots();
    }
    private void SyncSlots(){
        syncing=true;
        slots.Items.Clear();
        int i=view.Selected;
        foreach(var p in view.Ports[i])slots.Items.Add($"{slots.Items.Count+1:00}    ·    {p.Width} m");
        slots.SelectedIndex=slots.Items.Count-1;
        view.Slot=slots.SelectedIndex;
        syncing=false;UpdateHint();view.Invalidate();
    }
    private void RestorePorts(JsonElement data){
        foreach(var list in view.Ports)list.Clear();
        if(data.TryGetProperty("PortList",out var ports)){
            foreach(var p in ports.EnumerateArray()){
                int i=Array.IndexOf(Preview.Faces,p.GetProperty("Face").GetString());
                view.Ports[i].Add(new(new(p.GetProperty("U").GetSingle(),p.GetProperty("V").GetSingle()),p.GetProperty("Size").GetSingle()));
            }
        }else{
            foreach(string key in new[]{"Ports","Extra"})
                if(data.TryGetProperty(key,out var old))
                foreach(var p in old.EnumerateObject()){
                    int i=Array.IndexOf(Preview.Faces,p.Name);
                    if(i<0 || data.TryGetProperty("Disabled",out var disabled)&&disabled.EnumerateArray().Any(x=>x.GetString()==p.Name))continue;
                    view.Ports[i].Add(new(new(p.Value[0].GetSingle(),p.Value[1].GetSingle()),1.5f));
                }
        }
        SyncSlots();
    }
    private void AddMotionControls(CheckBox edit){
        var plane=new ComboBox{Bounds=new(230,252,195,30),DropDownStyle=ComboBoxStyle.DropDownList};
        plane.Items.AddRange(["XY • Front","ZY • Left","XZ • Top"]);plane.SelectedIndex=0;
        page.Controls.AddRange([pin,plane,motion,new Label{Bounds=new(16,348,416,72),Text="Motion tracks the pink tool marker along local Z. Set velocity and travel on Machine. Anchor edits snap to 25 cm."}]);
        void SetPlane(){
            view.AnchorEdit=pin.Checked;
            view.Editing=edit.Checked||pin.Checked;
            view.Selected=pin.Checked?2*plane.SelectedIndex:((ComboBox)inputs["Face"]).SelectedIndex;
            view.Invalidate();UpdateHint();
        }
        pin.CheckedChanged+=(_,_)=>{motion.Checked=false;SetPlane();};
        plane.SelectedIndexChanged+=(_,_)=>SetPlane();
        view.AnchorMoved=p=>{
            inputs["AnchorX"].Text=p.X.ToString(CultureInfo.InvariantCulture);
            inputs["AnchorY"].Text=p.Y.ToString(CultureInfo.InvariantCulture);
            inputs["AnchorZ"].Text=p.Z.ToString(CultureInfo.InvariantCulture);
        };
        var import=new Button{Text="Preview tool FBX…",Bounds=new(222,296,203,37)};
        page.Controls.Add(import);
        import.Click+=async (_,_)=>{
            using var file=new OpenFileDialog{Filter="Tool model|*.fbx"};
            if(file.ShowDialog()==DialogResult.OK)await ImportPreview(file.FileName,true);
        };
        var time=new Stopwatch();
        motion.CheckedChanged+=(_,_)=>{
            view.Animating=motion.Checked;view.Travel=0;time.Restart();clock.Enabled=motion.Checked;view.Invalidate();
        };
        clock.Tick+=(_,_)=>{
            if(curve!=null){ShowSample(time.Elapsed.TotalSeconds,true);return;}
            float Value(string id,float max)=>float.TryParse(inputs[id].Text,CultureInfo.InvariantCulture,out float f)&&f>0&&f<=max?f:0;
            float distance=Value("AnimationDistance",5);
            float phase=(float)time.Elapsed.TotalSeconds*Value("AnimationSpeed",10);
            view.Travel=distance==0?0:distance-Math.Abs(phase%(distance*2)-distance);view.Invalidate();
        };
        FormClosed+=(_,_)=>clock.Dispose();
    }

    internal void LoadMesh(string path){
        var mesh=new FbxMesh(path);
        tabs.SelectedTab=tabs.TabPages.Cast<TabPage>().First(t=>t.Text=="FBX");
        view.Mesh=mesh;UpdateHint();view.Invalidate();
    }
    private void AddFbxControls(){
        Field("PreviewFile","Preview FBX","",6);
        var load=new Button{Bounds=new(16,y,415,42),Text="Load textured preview"};
        page.Controls.AddRange([load,new Label{Bounds=new(16,y+65,420,175),Text="Select an FBX or set the import folder on Appearance to preview the selected stage. Blender reads the mesh and UVs. Trim RGB PNG overrides the trim material. Change tabs to return to the layout. Preview files do not replace the build assets."}]);
        load.Click+=async (_,_)=>{
            if(busy)return;
            string file=inputs["PreviewFile"].Text;
            if(string.IsNullOrWhiteSpace(file))file=Path.Combine(inputs["BodyFolder"].Text,new[]{"Frame","Assembly","Body","Damaged","Fracture"}[view.Stage]+".fbx");
            if(!File.Exists(file)||!file.EndsWith(".fbx",StringComparison.OrdinalIgnoreCase)){status.Text="Choose an FBX file first.";return;}
            await ImportPreview(file,false);
        };
    }
    private async Task ImportPreview(string file,bool tool){
            string temp=Path.GetTempFileName();
            try{
                busy=true;tabs.Enabled=test.Enabled=build.Enabled=false;status.Text="Reading FBX and texture maps…";
                var start=new ProcessStartInfo(inputs["Blender"].Text){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(var arg in new[]{"--background","--factory-startup","--disable-autoexec","--python-exit-code","1","--python",Path.Combine(root,"Preview-Fbx.py"),"--",Path.GetFullPath(file),temp,tool?"":inputs["TrimTexture"].Text,inputs["Accent"].Text})start.ArgumentList.Add(arg);
                using var process=Process.Start(start)!;
                var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                if(process.ExitCode!=0)throw new IOException((await stderr)+"\n"+await stdout);
                if(tool){
                    view.ToolMesh=new FbxMesh(temp);
                    motion.Checked=true;
                }else LoadMesh(temp);
                status.Text=Path.GetFileName(file)+"   ·   Preview only";
            }catch(Exception ex){status.Text="Could not load FBX.";MessageBox.Show(this,ex.Message);}
            finally{tabs.Enabled=test.Enabled=build.Enabled=true;busy=false;File.Delete(temp);}
    }
}
