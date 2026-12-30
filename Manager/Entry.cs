using System.Diagnostics;
using System.Runtime.InteropServices;
using SE2ML;

namespace StudioManager;

public static class Entry
{
    [STAThread]
    static int Main(string[] args)
    {
        string root=AppContext.BaseDirectory;
        try{
            Application.EnableVisualStyles();
            using var gate=new FileStream(Path.Combine(root,"Manager.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            ModManager.Start(Directory.CreateDirectory(Path.Combine(root,"Mods")),offline:true);
            using var form=new Library(root,false,File.Exists(Path.Combine(root,"Session.active")));
            if(args is ["--check"]){_=form.Handle;return 0;}
            Application.Run(form);
            gate.Dispose();
            if(form.Launch is {} launch)Process.Start(launch);
            return 0;
        }catch(Exception error){
            if(args.Length==0)MessageBox.Show(error.Message+"\nIf SE2 is open, use F7 instead.","Mod manager");
            return 1;
        }
    }

    public static void Open(string root,CancellationToken token,bool safe)
    {
        var thread=new Thread(()=>{
            try{
                using var window=new Library(root,true,safe);
                _=window.Handle;
                using var shutdown=token.Register(()=>{try{window.BeginInvoke(Application.ExitThread);}catch(InvalidOperationException){}});
                LoaderRuntime.Log("Manager ready. Press F7 in SE2.");
                if(safe)window.Show();
                Application.Run();
            }catch(Exception e){LoaderRuntime.Log("Manager stopped: "+e);}
        }){IsBackground=true,Name="SE2 ModKit manager"};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
}

internal sealed class Library:Form
{
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle,out uint pid);
    readonly System.Windows.Forms.Timer hotkey=new(){Interval=35};
    readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,HideSelection=false,
        BackColor=Color.FromArgb(22,35,47),ForeColor=Color.White,BorderStyle=BorderStyle.None,MultiSelect=false};
    readonly Label notice=new(){Dock=DockStyle.Bottom,Height=68,Padding=new(8,12,8,4),ForeColor=Color.Aquamarine,AutoEllipsis=true};
    readonly TextBox repo=new(){Width=250,PlaceholderText="GitHub owner/repository"};
    readonly CancellationTokenSource stop=new();
    internal ProcessStartInfo? Launch {get;private set;}
    readonly bool live;
    readonly string root;
    bool busy,down;
    Asset[] catalog=[];
    string source="";
    public Library(string home,bool running,bool safe)
    {
        root=home;live=running;
        Text="SE2 ModKit   /   Mod manager";
        Font=new Font("Segoe UI",10);
        StartPosition=FormStartPosition.CenterScreen;
        Size=new Size(960,600);MinimumSize=new Size(855,465);
        Padding=new Padding(20);
        BackColor=Color.FromArgb(11,23,34);ForeColor=Color.White;
        var header=new Label{Text=live?"MOD LIBRARY     /     IN GAME     ·     F7":"MOD LIBRARY     /     BEFORE LAUNCH",
            Dock=DockStyle.Top,Height=48,Font=new Font("Segoe UI Semibold",15)};
        var tools=new FlowLayoutPanel{Dock=DockStyle.Top,Height=52,AutoScroll=true};
        var web=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=54,AutoScroll=true,Padding=new(0,8,0,0)};
        list.Columns.Add("Mod",210);list.Columns.Add("Installed",105);list.Columns.Add("Status",210);
        list.Columns.Add("Available",105);list.Columns.Add("Dependencies",230);
        Controls.Add(list);Controls.Add(tools);Controls.Add(header);Controls.Add(web);Controls.Add(notice);
        Button Add(FlowLayoutPanel bar,string title,Func<Task> action){
            var button=new Button{Text=title,FlatStyle=FlatStyle.Flat,AutoSize=true,Height=34,
                Padding=new Padding(6,1,6,1),BackColor=Color.FromArgb(24,73,91),ForeColor=Color.White};
            button.FlatAppearance.BorderSize=0;
            button.Click+=async(_,_)=>{
                if(busy)return;
                busy=true;tools.Enabled=web.Enabled=false;
                try{await action();}
                catch(Exception e){notice.Text=e.GetBaseException().Message;}
                finally{busy=false;if(!IsDisposed){tools.Enabled=web.Enabled=true;RefreshRows();}}
            };
            bar.Controls.Add(button);
            return button;
        }
        Add(tools,"Install or update",Local);
        foreach(string action in new[]{"Enable","Disable","Reload","Remove"}){
            if(!live && action=="Reload")continue;
            Add(tools,action,async()=>{
                string id=Selected();
                if(action=="Remove" && !Ask("Move "+id+" to the Removed backup folder?"))return;
                notice.Text=await Task.Run(()=>ModManager.Change(action.ToLowerInvariant(),id));
            });
        }
        Add(tools,"Refresh",()=>Task.CompletedTask);
        if(!live && File.Exists(Path.Combine(home,"Play-SE2.exe"))){
            foreach(string label in new[]{"Play","Safe mode",".NET 10"}){
                Add(tools,label,()=>{
                    var args=label=="Safe mode"?"--safe":label==".NET 10"?"--net10":"";
                    var start=new ProcessStartInfo(Path.Combine(root,"Play-SE2.exe"),args){UseShellExecute=false};
                    if(label==".NET 10")SE2ML.Hosting.Net10Runtime.Configure(start);
                    Launch=start;
                    BeginInvoke(Close);return Task.CompletedTask;
                });
            }
        }
        web.Controls.Add(repo);
        var previews=new CheckBox{Text="Include previews",AutoSize=true,Padding=new(0,4,0,0)};
        web.Controls.Add(previews);
        string watch=Path.Combine(root,"Watch.txt");
        var remember=new CheckBox{Text="Check on open",AutoSize=true,Padding=new(0,4,0,0)};
        var check=Add(web,"Check releases",async()=>{
            source=repo.Text.Trim();catalog=[];
            notice.Text="Checking public releases…";
            catalog=await Asset.Catalog(source,stop.Token,previews.Checked);
            if(remember.Checked)File.WriteAllLines(watch,[source,previews.Checked.ToString()]);
            var rows=ModManager.Rows();
            int updates=catalog.Count(a=>rows.Any(s=>Same(s.Id,a.Id)&&s.Version<a.Version));
            notice.Text=$"{source}   /   {catalog.Length} packages · {updates} updates. Select a row to review.";
        });
        previews.CheckedChanged+=(_,_)=>{catalog=[];RefreshRows();};
        Add(web,"Get selected",async()=>{
            if(repo.Text.Trim()!=source)throw new InvalidOperationException("Check the repository first.");
            string id=Selected();
            var asset=catalog.SingleOrDefault(x=>Same(x.Id,id))??throw new InvalidOperationException("No matching release.");
            notice.Text="Downloading and checking SHA-256…";
            var packages=await Asset.Resolve([asset],catalog,stop.Token);
            await Confirm(packages,"GitHub · "+source);
        });
        web.Controls.Add(remember);
        remember.CheckedChanged+=(_,_)=>{
            if(!remember.Checked){
                try{File.Delete(watch);}
                catch(Exception error){notice.Text=error.Message;}
            }
        };
        if(!safe && File.Exists(watch)){
            var pref=File.ReadAllLines(watch);
            if(pref.Length==2 && bool.TryParse(pref[1],out bool allow)){
                repo.Text=pref[0];previews.Checked=allow;remember.Checked=true;
                Shown+=(_,_)=>check.PerformClick();
            }
        }
        notice.Text=safe?"Recovery mode. Startup mods were skipped or the last session ended unexpectedly. Review mods before enabling them.":
            "Choose trusted .se2mod packages. Select dependencies together. GitHub checks run only on request.";
        RefreshRows();
        FormClosing+=(_,e)=>{if(busy && e.CloseReason==CloseReason.UserClosing)e.Cancel=true;};
        if(!live)return;
        KeyPreview=true;
        KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape)Hide();};
        FormClosing+=(_,e)=>{if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();}};
        hotkey.Tick+=(_,_)=>{
            GetWindowThreadProcessId(GetForegroundWindow(),out uint pid);
            short key=GetAsyncKeyState((int)Keys.F7);
            bool pressed=pid==Environment.ProcessId && (key&0x8001)!=0;
            if(pressed&&!down){
                if(Visible)Hide();else{RefreshRows();Show();Activate();LoaderRuntime.Log("Manager opened.");}
            }
            down=pressed;
        };
        hotkey.Start();
    }
    static bool Same(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    bool Ask(string text)=>MessageBox.Show(this,text,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    string Selected()=>list.SelectedItems.Count==1?list.SelectedItems[0].Text:throw new InvalidOperationException("Select one mod first.");
    void RefreshRows(){
        string? selected=list.SelectedItems.Count==1?Selected():null;
        list.BeginUpdate();
        try{
            list.Items.Clear();
            var rows=ModManager.Rows();
            foreach(var row in rows){
                var available=catalog.FirstOrDefault(x=>Same(x.Id,row.Id));
                var entry=list.Items.Add(new ListViewItem([row.Id,row.Version.ToString(),row.State,available?.Version.ToString()??"",row.Requires]));
                if(available?.Version>row.Version)entry.ForeColor=Color.Gold;
                entry.Selected=selected==row.Id;
            }
            foreach(var a in catalog.Where(x=>!rows.Any(r=>Same(x.Id,r.Id))))
                list.Items.Add(new ListViewItem([a.Id,"—","Not installed",a.Version.ToString(),""])).ForeColor=Color.Aquamarine;
        }finally{list.EndUpdate();}
    }
    async Task Local(){
        using var dialog=new OpenFileDialog{Filter="SE2 ModKit packages|*.se2mod",Multiselect=true};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        if(dialog.FileNames.Length>16 || dialog.FileNames.Sum(x=>new FileInfo(x).Length)>67108864)
            throw new InvalidOperationException("Select up to 16 packages and 64 MiB.");
        var files=dialog.FileNames;
        await Confirm(await Task.Run(()=>files.Select(ModBundle.Read).ToArray()),"Local files");
    }
    async Task Confirm(IReadOnlyList<ModBundle> packages,string origin){
        string plan=string.Join("\n",packages.Select(x=>$"{x.Id}  v{x.Metadata.Version}   SHA256 {x.Hash[..16]}…"));
        if(!Ask($"{origin}\n\n{plan}\n\nMods run with your Windows permissions. Install all listed packages from this trusted source?"))return;
        notice.Text=await Task.Run(()=>ModManager.Install(packages));
    }
    protected override void Dispose(bool disposing){
        if(disposing){hotkey.Dispose();stop.Cancel();}
        base.Dispose(disposing);
    }
}
