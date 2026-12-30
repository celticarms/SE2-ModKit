using System.Globalization;

namespace SE2ML;

public sealed record HudMenuItem(string Label,Action Selected);

public sealed partial class HudWindow
{
    private sealed class Shortcut(string title,KeyChord chord,Action<KeyChord> change):Row(title)
    {
        internal KeyChord Value=chord;
        internal readonly Action<KeyChord> Change=change;
    }
    private sealed record Popup(string Title,HudMenuItem[] Options,float X,float Y,Carry? Transfer=null);
    private Popup? popup;
    private string quantity="";
    private bool replaceQuantity;
    private Func<IReadOnlyList<HudMenuItem>>? contextMenu;

    public HudWindow ContextMenu(Func<IReadOnlyList<HudMenuItem>> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        if(IsOpen) throw new InvalidOperationException("Configure before opening.");
        contextMenu=build;
        return this;
    }

    /// <summary>Call from a window callback. Closing or losing focus cancels the action.</summary>
    public void Confirm(string question,Action confirmed)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        if(!HasCursor) throw new InvalidOperationException("Open the window first.");
        popup=new(question,[new("Confirm",confirmed)],-1,-1);
    }

    private static bool ValidKey(int k)=>k is >=8 and <=254 and not (16 or 17 or 18 or 27 or 91 or 92 or 119 or >=160 and <=165);
    public HudWindow BindKey(string name,string label,KeyChord fallback,Action<KeyChord> changed)
    {
        if(!ValidKey(fallback.Key)) throw new ArgumentOutOfRangeException(nameof(fallback));
        var chord=Restore(name,fallback);
        if(!ValidKey(chord.Key)) chord=fallback;
        return Add(new Shortcut(Short(label,12),chord,Bind(name,chord,changed)));
    }

    private void KeyRow(HudCanvas ui,Shortcut key,HudRect box,bool select)
    {
        var f=ui.Frame;
        if(select) active=key;
        if(active==key)
        {
            bool Mod(int k,int l)=>f.Keys.Down(k)||f.Keys.Down(l)||f.Keys.Down(l+1);
            for(int k=8;k<255;k++)
            {
                if(!ValidKey(k)||!f.Pressed(k)) continue;
                key.Change(key.Value=new(k,Mod(17,162),Mod(16,160),Mod(18,164)));
                active=null;
                break;
            }
        }
        var v=key.Value;
        var name=v.Key switch
        {
            >=112 and <=135=>"F"+(v.Key-111),
            >=65 and <=90 or >=48 and <=57=>((char)v.Key).ToString(),
            _=>"VK"+v.Key
        };
        var label=(v.Ctrl?"Ctrl+":"")+(v.Shift?"Shift+":"")+(v.Alt?"Alt+":"")+name;
        ui.Label(new(box.X+12,box.Y+10),active==key?"Press keys...":label,Aqua,.55f);
    }

    private void AskAmount(Carry item,decimal initial)
    {
        quantity=initial.ToString("G29",CultureInfo.InvariantCulture);
        replaceQuantity=true;
        popup=new($"Move {item.Stack.Name} to #{item.Target.BlockId}",[],-1,-1,item);
    }

    private void PaintPopup(HudCanvas ui,Popup dialog)
    {
        var f=ui.Frame;
        if(f.Pressed(27)||f.Pressed(MouseButtons.Right)) { popup=null; return; }
        bool click=f.Pressed(MouseButtons.Left);
        bool menu=dialog.X>=0;
        float w=menu?292:422,h=menu?dialog.Options.Length*42+16:dialog.Transfer==null?132:222;
        float x=Math.Clamp(menu?dialog.X:(f.Gui.Width-w)/2,0,Math.Max(0,f.Gui.Width-w));
        float y=Math.Clamp(menu?dialog.Y:(f.Gui.Height-h)/2,0,Math.Max(0,f.Gui.Height-h));
        var panel=new HudRect(x,y,w,h);
        bool Hit(HudRect box)=>box.Contains(f.Mouse.X,f.Mouse.Y);
        if(click && !Hit(panel)) { popup=null; return; }
        ui.Panel(panel,Aqua);
        bool Button(float left,float top,float length,string label,bool enabled=true)
        {
            var box=new HudRect(x+left,y+top,length,38);
            bool hover=enabled && Hit(box);
            ui.Fill(box,hover?Hover:Ink);
            ui.Label(new(box.X+10,box.Y+7),Short(label,Math.Max(3,(int)(length/12)-1)),enabled?Aqua:new HudColor(145,145,145),.53f);
            return hover && click;
        }
        if(menu)
        {
            for(int i=0;i<dialog.Options.Length;i++)
                if(Button(10,8+i*42,w-20,dialog.Options[i].Label))
                {
                    popup=null;
                    dialog.Options[i].Selected();
                    break;
                }
            return;
        }
        ui.Label(new(x+16,y+16),Short(dialog.Title,34),HudColor.White,.56f);
        if(Button(16,h-54,180,"Cancel")) { popup=null; return; }
        if(dialog.Transfer is not { } item)
        {
            if(Button(220,h-54,184,"Confirm")) { popup=null; dialog.Options[0].Selected(); }
            return;
        }
        if(f.Pressed(8) && quantity.Length>0) { quantity=quantity[..^1]; replaceQuantity=false; }
        foreach(char c in HudCursor.Text??"")
        {
            if(!char.IsAsciiDigit(c) && c!='.' && c!=',') continue;
            if(replaceQuantity) { quantity=""; replaceQuantity=false; }
            if(quantity.Length<20) quantity+=c==','?'.':c;
        }
        decimal max=item.Stack.Amount;
        if(Button(16,94,115,"One")) { quantity=Math.Min(1,max).ToString(CultureInfo.InvariantCulture); replaceQuantity=true; }
        if(Button(148,94,115,"Half")) { quantity=(max/2).ToString("G29",CultureInfo.InvariantCulture); replaceQuantity=true; }
        if(Button(280,94,124,"All")) { quantity=max.ToString("G29",CultureInfo.InvariantCulture); replaceQuantity=true; }
        ui.Label(new(x+16,y+52),"Quantity  "+quantity+"|",Aqua,.55f);
        bool valid=decimal.TryParse(quantity,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount) && amount>0 && amount<=max;
        ui.Label(new(x+16,y+136),valid?"Available  "+max:"Enter a positive amount up to "+max,HudColor.White,.48f);
        if(Button(220,h-54,184,"Move",valid))
        {
            popup=null;
            var pair=pages[selectedPage].Transfer!();
            if(!((pair.Left==item.Source && pair.Right==item.Target)||(pair.Right==item.Source && pair.Left==item.Target)) ||
                api.GetInventory(item.Source)?.Items.Contains(item.Stack)!=true || api.GetInventory(item.Target)==null)
            {
                api.ShowNotification("Inventory changed. Select again.",NoticeKind.Warning);
                return;
            }
            if(Interlocked.CompareExchange(ref moving,1,0)==0) _=Move(item,amount);
        }
    }
}
