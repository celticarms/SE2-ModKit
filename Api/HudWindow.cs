using System.Globalization;

namespace SE2ML;

internal static class HudCursor
{
    internal static HudWindow? Owner;
    internal static volatile HudWindow? Captured;
    [ThreadStatic] internal static string? Text;
}

public sealed partial class ModContext
{
    /// <summary>Create a hidden world-scoped window. Add controls before opening it.</summary>
    public HudWindow CreateHudWindow(string id,string title) => new(this,id,title);
}

/// <summary>A draggable, exclusive client window. Coordinates persist by mod, world and ID.</summary>
public sealed partial class HudWindow : IDisposable
{
    private sealed record Layout(float X,float Y,float Width=456,int Slots=0);
    private bool resizing;
    private float anchorX,anchorY,width;
    private void SaveLayout()
    {
        try { settings?.Write(key,layout); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { api.Log($"Layout save failed: {e.Message}"); }
    }
    private abstract class Row(string title)
    {
        internal readonly string Title=title;
        internal string? Help;
    }
    private sealed class RangeRow(string title,float min,float max,float initial,Action<float> changed):Row(title)
    {
        internal readonly float Min=min,Max=max;
        internal float Value=initial;
        internal readonly Action<float> Changed=changed;
    }
    private sealed class ListRow(string title,string[] options,int index,Action<int> changed):Row(title)
    {
        internal readonly string[] Options=options;
        internal int Index=index;
        internal readonly Action<int> Changed=changed;
    }
    private sealed class EditRow(string title,string initial,Action<string> changed):Row(title)
    {
        internal string Value=initial;
        internal readonly Action<string> Changed=changed;
    }

    private readonly ModContext api;
    private readonly string key,title;
    private readonly IDisposable subscription;
    private readonly CancellationToken lifetime;
    private readonly CancellationTokenRegistration cancellation;
    private readonly ModSettings? settings;
    private Layout layout=new(.5f,.35f);
    private int disposed,reset;
    private bool dragging,closing;
    private float dx,dy;
    private Row? active;
    private static readonly HudColor Aqua=new(95,230,207), Ink=new(14,32,44), Hover=new(35,76,90);
    internal static string Short(string value,int count)
    {
        var info=new StringInfo(value);
        return info.LengthInTextElements>count ? info.SubstringByTextElements(0,count-1)+"…" : value;
    }

    private IDisposable? refreshJob;
    internal void AttachRefresh(IDisposable job)
    {
        refreshJob=job;
        if(Volatile.Read(ref disposed)!=0) Interlocked.Exchange(ref refreshJob,null)?.Dispose();
    }

    internal HudWindow(ModContext api,string id,string title,int initialWidth=456)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        this.api=api;
        layout=layout with { Width=initialWidth };
        this.title=Short(title,23);
        key="SE2ML.HudWindow."+id;
        lifetime=api.WorldStopping;
        try
        {
            settings=api.Settings;
            if(settings.TryRead<Layout>(key,out var saved) && saved!=null)
                layout=new(Math.Clamp(saved.X,0,1),Math.Clamp(saved.Y,0,1),Math.Clamp(saved.Width,456,1400),Math.Clamp(saved.Slots,0,18));
        }
        catch(InvalidOperationException) { /* No saved world key. */ }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { api.Log($"Layout read failed: {e.Message}"); }
        subscription=api.OnClientFrame(Draw);
        cancellation=lifetime.UnsafeRegister(static state=>((HudWindow)state!).Dispose(),this);
    }

    public bool IsOpen => ReferenceEquals(Volatile.Read(ref HudCursor.Owner),this);
    public bool HasCursor => IsOpen && ReferenceEquals(HudCursor.Captured,this);
    public bool TryOpen() => Open(false);
    private bool Open(bool menu)
    {
        if(Volatile.Read(ref disposed)!=0 || lifetime.IsCancellationRequested) return false;
        var owner=Interlocked.CompareExchange(ref HudCursor.Owner,this,null);
        if(owner!=null) return !menu && ReferenceEquals(owner,this);
        directory=menu;
        if(Volatile.Read(ref disposed)==0 && !lifetime.IsCancellationRequested) return true;
        Close();
        return false;
    }
    public void Close()
    {
        ScriptEditor?.CancelRun();
        Flush();
        Interlocked.Exchange(ref reset,1);
        Interlocked.CompareExchange(ref HudCursor.Owner,null,this);
    }
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0) return;
        lock(Gate) editors=editors.Where(w=>w!=this).ToArray();
        Close();
        Interlocked.Exchange(ref refreshJob,null)?.Dispose();
        subscription.Dispose();
        cancellation.Unregister();
    }

    private HudWindow Add(Row row)
    {
        if(IsOpen || pages[^1].Read!=null || pages[^1].Transfer!=null) throw new InvalidOperationException("Configure controls on an empty or form tab before opening.");
        pages[^1].Rows.Add(row);
        return this;
    }

    public HudWindow Slider(string label,float min,float max,float value,Action<float> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if(!(max>min) || !float.IsFinite(max-min) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(max));
        return Add(new RangeRow(Short(label,12),min,max,Math.Clamp(value,min,max),changed));
    }

    public HudWindow Dropdown(string label,IReadOnlyList<string> options,int selected,Action<int> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if(options.Count is <1 or >6 || (uint)selected>=options.Count) throw new ArgumentOutOfRangeException(nameof(selected));
        return Add(new ListRow(Short(label,12),options.Select(s=>Short(s,14)).ToArray(),selected,changed));
    }

    public HudWindow TextField(string label,string initial,Action<string> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        return Add(new EditRow(Short(label,12),Clean(initial),changed));
    }

    private static string Clean(string input)
    {
        var s=new string(input.Where(c=>!char.IsControl(c)).ToArray());
        if(s.Length<=64) return s;
        return s[..(char.IsHighSurrogate(s[63]) ? 63 : 64)];
    }

    internal bool CursorOnly { get; init; }
    private void Draw(ClientFrame frame)
    {
        if(CursorOnly) return;
        if(ScriptEditor is {} editor)
        {
            if(!IsOpen || !frame.Gui.HudVisible() || frame.Gui.ChatOpen)return;
            bool interactive=HasCursor && frame.Gui.Focused;
            var view=interactive ? frame : frame with { Keys=default,Mouse=default };
            try { editor.Paint(new(api,view),this,interactive?HudCursor.Text:null,interactive); }
            catch { Dispose();throw; }
            return;
        }
        if(Interlocked.Exchange(ref reset,0)!=0 || !HasCursor || !frame.Gui.Focused || !frame.Gui.HudVisible())
        {
            dragging=closing=resizing=false;
            carried=null;
            popup=null;
            active=null;
        }
        if(!HasCursor || !frame.Gui.Focused || !frame.Gui.HudVisible())
        {
            Flush();
            return;
        }
        try
        {
            if(popup is { } dialog) PaintPopup(new(api,frame),dialog);
            else Paint(new(api,frame));
            if(active is not RangeRow) Flush();
        }
        catch { Dispose(); throw; }
    }

    private void Paint(HudCanvas ui)
    {
        var f=ui.Frame;
        if(f.Pressed(27)) { Close(); return; }
        bool down=f.Mouse.Down(MouseButtons.Left),click=f.Pressed(MouseButtons.Left);
        float mx=f.Mouse.X,my=f.Mouse.Y;
        width=Math.Clamp(layout.Width,456,Math.Max(456,f.Gui.Width));
        var listSnapshot=editors;
        var page=pages[selectedPage];
        var rows=page.Rows;
        bool tabs=!directory && pages[0].Name!="";
        bool registered=listSnapshot.Contains(this);
        int chrome=66+(tabs?48:0);
        int capacity=Math.Clamp((f.Gui.Height-chrome)/64,1,18);
        int normal=tabs || page.Read!=null || page.Transfer!=null || directory ? 6 : Math.Max(1,Math.Min(6,rows.Count));
        int slots=Math.Min(capacity,layout.Slots>0 ? layout.Slots : normal);
        float height=chrome+slots*64;
        float maxX=Math.Max(0,f.Gui.Width-width),maxY=Math.Max(0,f.Gui.Height-height);
        float x=MathF.Round(maxX*layout.X),y=MathF.Round(maxY*layout.Y);
        bool Hit(HudRect r)=>r.Contains(mx,my);
        if(click && Hit(new(x+width-20,y+height-20,20,20)))
        {
            resizing=true;
            anchorX=x; anchorY=y;
            dx=x+width-mx; dy=y+height-my;
            active=null;
        }
        if(resizing)
        {
            x=anchorX; y=anchorY;
            width=Math.Clamp(mx+dx-x,456,Math.Max(456,Math.Min(1400,f.Gui.Width-x)));
            slots=Math.Clamp((int)MathF.Round((my+dy-y-chrome)/64),Math.Min(3,capacity),capacity);
            slots=Math.Min(slots,Math.Max(1,(int)(f.Gui.Height-y-chrome)/64));
            height=chrome+slots*64;
            click=false;
            if(!down)
            {
                resizing=false;
                layout=new(x/Math.Max(1,f.Gui.Width-width),y/Math.Max(1,f.Gui.Height-height),width,slots);
                SaveLayout();
            }
        }
        if(!directory && page.Transfer==null && contextMenu!=null && !down && Hit(new(x,y,width,height)) && f.Pressed(MouseButtons.Right))
        {
            var entries=contextMenu().Take(8).ToArray();
            active=null;
            if(entries.Length>0) this.popup=new("",entries,mx,my);
            return;
        }
        var closeBox=new HudRect(x+width-50,y,50,46);
        if(click && Hit(closeBox)) closing=true;
        if(closing && !down)
        {
            closing=false;
            if(Hit(closeBox)) { Close(); return; }
        }
        var back=new HudRect(x+width-141,y,90,46);
        if(registered && !directory && click && Hit(back))
        {
            directory=true;
            active=null;
            return;
        }
        if(click && Hit(new(x,y,width-50,46)))
        {
            dragging=true;
            dx=mx-x; dy=my-y;
            active=null;
        }
        if(dragging)
        {
            x=Math.Clamp(mx-dx,0,maxX); y=Math.Clamp(my-dy,0,maxY);
            if(!down)
            {
                dragging=false;
                layout=layout with { X=x/Math.Max(maxX,1),Y=y/Math.Max(maxY,1) };
                SaveLayout();
            }
        }
        ui.Panel(new(x,y,width,height),Aqua);
        ui.Label(new(x+width-19,y+height-22),"//",Aqua,.43f);
        ui.Fill(new(x+4,y,width-4,46),Hover);
        ui.Label(new(x+20,y+10),directory ? "Mod settings" : registered ? Short(title,18) : title,Aqua);
        if(registered && !directory) ui.Label(new(back.X+6,y+11),"< Mods",Aqua,.6f);
        ui.Label(new(x+width-34,y+10),"X",HudColor.White);
        float start=y+56;
        if(directory)
        {
            Scroll(ui,ref directoryOffset,listSnapshot.Length,slots,x,start,slots*64-16,click);
            for(int i=0;i<slots && i+directoryOffset<listSnapshot.Length;i++)
            {
                var target=listSnapshot[i+directoryOffset];
                var item=new HudRect(x+14,start+i*64,width-40,52);
                ui.Fill(item,Hit(item)?Hover:Ink);
                ui.Label(new(x+24,item.Y+4),Short(target.api.Id,31),Aqua,.59f);
                ui.Label(new(x+24,item.Y+27),target.title,HudColor.White,.5f);
                if(click && !dragging && Hit(item))
                {
                    if(target==this) directory=false;
                    else
                    {
                        Close();
                        target.TryOpen();
                    }
                    return;
                }
            }
            return;
        }
        if(tabs)
        {
            float step=(width-28)/pages.Count;
            for(int i=0;i<pages.Count;i++)
            {
                var tab=new HudRect(x+14+i*step,start,step-3,38);
                ui.Fill(tab,i==selectedPage || Hit(tab)?Hover:Ink);
                ui.Label(new(tab.X+8,start+6),Short(pages[i].Name,(int)(step/12)-1),i==selectedPage?Aqua:HudColor.White,.56f);
                if(click && !dragging && Hit(tab))
                {
                    selectedPage=i;
                    active=null;
                    return;
                }
            }
            start+=48;
        }
        if(page.Transfer!=null)
        {
            PaintTransfer(ui,page,x,start,slots,click,down);
            return;
        }
        if(page.Read!=null)
        {
            Browse(ui,page,x,start,slots,click);
            return;
        }
        Scroll(ui,ref page.Offset,rows.Count,slots,x,start,slots*64-16,click);
        var menu=active as ListRow;
        bool choose=menu!=null && click;
        if(click && !dragging) active=null;
        HudRect? helpTarget=null;
        string helpText="";
        for(int i=page.Offset;i<Math.Min(rows.Count,page.Offset+slots);i++)
        {
            var row=rows[i];
            float top=start+64*(i-page.Offset);
            var box=new HudRect(x+190,top,width-210,46);
            var whole=new HudRect(x+14,top,width-34,46);
            if(Hit(whole) && row.Help!=null && !down && !choose) { helpTarget=whole; helpText=row.Help; }
            bool hit=Hit(box);
            bool select=hit && click && !choose && !dragging;
            ui.Label(new(x+18,top+10),row.Title,HudColor.White,.6f);
            ui.Fill(box,hit || active==row ? Hover : Ink);
            switch(row)
            {
                case Shortcut keyRow:
                    KeyRow(ui,keyRow,box,select);
                    break;
                case CheckRow check:
                    if(select) check.Changed(check.Value=!check.Value);
                    ui.Fill(new(box.X+12,top+10,26,26),Hover);
                    if(check.Value) ui.Icon(new(box.X+25,top+23),HudIcon.Check,Aqua);
                    ui.Label(new(box.X+52,top+10),check.Value?"On":"Off",check.Value?Aqua:HudColor.White,.6f);
                    break;
                case RangeRow range:
                    if(select) active=range;
                    if(active==range)
                    {
                        var value=range.Min+(range.Max-range.Min)*Math.Clamp((mx-box.X)/box.Width,0,1);
                        if(range.Value!=value) range.Changed(range.Value=value);
                        if(!down) active=null;
                    }
                    ui.Progress(new(box.X,top+38,box.Width,8),(range.Value-range.Min)/(range.Max-range.Min),Aqua);
                    ui.Label(new(box.X+12,top+6),range.Value.ToString("0.##"),Aqua,.65f);
                    break;
                case ListRow list:
                    if(select) active=list;
                    ui.Label(new(box.X+12,top+10),list.Options[list.Index]+"  v",Aqua,.6f);
                    break;
                case EditRow edit:
                    if(select) active=edit;
                    if(active==edit)
                    {
                        var value=edit.Value;
                        if(f.Pressed(8) && value.Length>0) value=value[..StringInfo.ParseCombiningCharacters(value)[^1]];
                        if(!string.IsNullOrEmpty(HudCursor.Text)) value=Clean(value+HudCursor.Text);
                        if(value!=edit.Value) edit.Changed(edit.Value=value);
                        if(f.Pressed(13)) active=null;
                    }
                    var info=new StringInfo(edit.Value);
                    ui.Label(new(box.X+12,top+10),(info.LengthInTextElements<=14 ? edit.Value : info.SubstringByTextElements(info.LengthInTextElements-14))+
                        (active==edit ? "|" : ""),Aqua,.6f);
                    break;
            }
        }
        if(helpTarget is { } targetRect) ui.Tooltip(targetRect,helpText);
        if((menu ?? active as ListRow) is { } popup && !dragging)
        {
            float left=x+width+6;
            if(left+250>f.Gui.Width) left=x-256;
            if(left<0) left=Math.Max(0,f.Gui.Width-250);
            float top=Math.Clamp(start+64*(rows.IndexOf(popup)-page.Offset),0,Math.Max(0,f.Gui.Height-44*popup.Options.Length));
            for(int i=0;i<popup.Options.Length;i++)
            {
                var item=new HudRect(left,top+44*i,250,44);
                ui.Fill(item,Hit(item)?Hover:Ink);
                ui.Label(new(left+14,item.Y+10),popup.Options[i],popup.Index==i?Aqua:HudColor.White,.6f);
                if(choose && Hit(item) && popup.Index!=i) popup.Changed(popup.Index=i);
            }
        }
    }
}
