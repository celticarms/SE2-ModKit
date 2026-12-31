using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lcd;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.EngineComponents;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private sealed class Display(LcdMultiPanelComponent lcd,int index,LcdPanelSurfaceState state,SurfaceAccess.Slot slot)
    {
        internal readonly LcdMultiPanelComponent Panel=lcd;
        internal readonly int Index=index;
        internal readonly SurfaceAccess.Slot Slot=slot;
        internal LcdPanelSurfaceState Last=state;
        internal LcdPanelSurfaceState? Original;
    }

    private readonly Dictionary<(long Block,int Surface),Display> displays=[];
    private readonly Dictionary<long,int> displayCounts=[];
    private static TextSurfaceInfo ReadDisplay(long id,int number,LcdMultiPanelComponent panel,int index,LcdPanelSurfaceState s)
    {
        static HudColor Color(ColorSRGB c) => new(c.R,c.G,c.B,c.A);
        var size=panel.Definition.Surfaces[index].Resolution;
        bool rotate=s.Orientation is LcdScreenOrientation.Deg90 or LcdScreenOrientation.Deg270;
        var settings=new TextSurfaceSettings(s.Text ?? "",s.Content==LcdPanelContent.TextAndImage,s.FontSize,
            Color(s.TextColor),Color(s.BackgroundColor),(HudAlignment)s.HorizontalAlignment,s.Padding,s.PreserveAspectRatio);
        return new(id,number,panel.GetSurfaceEffectiveDisplayName(index),rotate ? size.Y : size.X,
            rotate ? size.X : size.Y,settings,s.Images is { Length:>0 },false,false);
    }

    private static void SetMeasure(SurfaceAccess.Slot slot,LcdPanelSurfaceState state)
    {
        var fontHandle=state.Font;
        slot.Measure=(text,scale)=>
        {
            var font=RenderEngineComponent.Instance.RenderContracts.GetUISystem().GetFont(fontHandle);
            if(font.EmSizePx<=0) return null;
            var size=font.MeasureString(text.AsSpan())*(30f*scale/font.EmSizePx);
            return new HudPoint(size.X,size.Y);
        };
    }

    private void TrackTextSurfaces(CubeBlockComponent block,long id)
    {
        int number=0;
        foreach(var panel in block.Entity.Components.OfType<LcdMultiPanelComponent>())
        for(int i=0;i<panel.SurfaceCount;i++,number++)
        {
            try
            {
                var state=panel.GetSurfaceState(i);
                var slot=new SurfaceAccess.Slot(ReadDisplay(id,number,panel,i,state));
                SetMeasure(slot,state);
                displays[(id,number)]=new(panel,i,state,slot);
                SurfaceAccess.Slots[(id,number)]=slot;
            }
            catch(Exception ex) { Report(ex); }
        }
        if(number>0) displayCounts[id]=number;
    }

    private void SampleTextSurfaces()
    {
        foreach(var (key,display) in displays)
        {
            try { UpdateDisplay(key,display,false); }
            catch(Exception ex)
            {
                lock(display.Slot) display.Slot.Releasing=true;
                Report(ex);
            }
        }
    }

    private void UpdateDisplay((long Block,int Surface) key,Display display,bool closing)
    {
        static ColorSRGB Color(HudColor c) => new(c.R,c.G,c.B,c.A);
        var slot=display.Slot;
        var panel=display.Panel;
        int index=display.Index;
        var state=panel.GetSurfaceState(index);
        lock(slot)
        {
            slot.Reserved=screens.ContainsKey(key);
            if(!state.Equals(display.Last) || slot.Reserved)
            {
                // An external edit wins, even if the next operation was a restore.
                slot.Reset();
                display.Original=null;
            }
            if(slot.Owner!=null)
            {
                bool permitted=ClientAccess.Current?.Session.LocalPlayerId==slot.Identity &&
                    (OwnershipAccess.CanEdit(key.Block) && MayUseUnrestricted(key.Block,slot.Identity) ||
                    OwnershipAccess.OwnsBare(key.Block) && renderBlocks.TryGetValue(key.Block,out var block) &&
                    OwnsBareMagnet(block,slot.Identity));
                if(closing || slot.Releasing || slot.Token.IsCancellationRequested || !permitted)
                {
                    if(permitted && display.Original is { } original) panel.SetSurfaceState(index,original);
                    slot.Reset();
                    display.Original=null;
                }
                else if(slot.Draft is { } edit)
                {
                    var next=state;
                    next.Text=slot.Label ?? edit.Text;
                    next.Content=edit.ShowText ? LcdPanelContent.TextAndImage : LcdPanelContent.None;
                    next.TextColor=Color(edit.TextColor);
                    next.BackgroundColor=Color(edit.Background);
                    next.FontSize=edit.FontSize;
                    next.Padding=edit.Padding;
                    next.HorizontalAlignment=(HorizontalAlignment)edit.Alignment;
                    next.PreserveAspectRatio=edit.PreserveAspectRatio;
                    display.Original??=state;
                    if(!state.Equals(next)) panel.SetSurfaceState(index,next);
                    slot.Draft=null;
                }
            }
            var confirmed=panel.GetSurfaceState(index);
            if(!confirmed.Equals(display.Last))
            {
                slot.Live=ReadDisplay(key.Block,key.Surface,panel,index,confirmed);
                SetMeasure(slot,confirmed);
                if(slot.Label!=null)
                {
                    if(confirmed.Text==slot.Label && confirmed.Content==LcdPanelContent.TextAndImage)
                    {
                        LcdAccess.Ready[slot.Label]=slot;
                    }
                    else slot.ClearGraphics();
                }
                display.Last=confirmed;
            }
        }
    }

    private void ForgetTextSurfaces(long id)
    {
        if(!displayCounts.Remove(id,out var count)) return;
        for(int i=0;i<count;i++)
            if(displays.Remove((id,i)) && SurfaceAccess.Slots.TryRemove((id,i),out var slot))
                lock(slot) slot.Reset();
    }

    private void CloseTextSurfaces()
    {
        foreach(var (key,display) in displays)
        {
            try { if(display.Original!=null) UpdateDisplay(key,display,true); }
            catch(Exception ex) { Report(ex); }
            lock(display.Slot) display.Slot.Reset();
            SurfaceAccess.Slots.TryRemove(key,out _);
        }
        displays.Clear();
        displayCounts.Clear();
    }
}
