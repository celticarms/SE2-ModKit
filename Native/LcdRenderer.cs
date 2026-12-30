using System.Reflection;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render.Lcd;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lcd;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.EngineComponents;

namespace SE2ML.Native;

public sealed partial class ClientObserver
{
    // Keen publishes the context and render target but has no public accessor for this array.
    // Read it on the client scene thread. Never store a target after the frame or alter its lifetime.
    private static readonly FieldInfo? contexts=typeof(LcdPanelSurfaceRenderComponent)
        .GetField("_surfaces",BindingFlags.Instance|BindingFlags.NonPublic);
    private readonly HashSet<LcdPanelSurfaceRenderComponent> lcdRenderers=new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string,LcdPanelSurfaceContext?> lcdTargets=new(StringComparer.Ordinal);
    private bool watchingLcd,lcdError,lcdLogged;

    private void TrackLcd(Entity entity)
    {
        foreach(var component in entity.Components)
            if(component is LcdPanelSurfaceRenderComponent lcd) lcdRenderers.Add(lcd);
    }
    private void ForgetLcd(Entity entity)
    {
        foreach(var component in entity.Components)
            if(component is LcdPanelSurfaceRenderComponent lcd) lcdRenderers.Remove(lcd);
    }
    private void CloseLcdFrames()
    {
        if(!watchingLcd) return;
        Session.OnEntityAddedToScene.Remove(TrackLcd);
        Session.OnEntityRemovedFromScene.Remove(ForgetLcd);
        lcdRenderers.Clear();
        lcdTargets.Clear();
        watchingLcd=false;
    }

    private void DrawLcdFrames(long frame)
    {
        if(lcdError || frame%3!=0) return;
        try
        {
            if(LcdAccess.Ready.IsEmpty) { CloseLcdFrames();return; }
            if(contexts?.FieldType!=typeof(LcdPanelSurfaceContext[]))
                throw new NotSupportedException("The installed LCD renderer does not expose compatible surface contexts.");
            if(!watchingLcd)
            {
                foreach(var entity in Session.Entities) TrackLcd(entity);
                Session.OnEntityAddedToScene.Add(TrackLcd);
                Session.OnEntityRemovedFromScene.Add(ForgetLcd);
                watchingLcd=true;
            }
            foreach(var renderer in lcdRenderers)
            {
                if(contexts.GetValue(renderer) is not LcdPanelSurfaceContext[] surfaces) continue;
                foreach(var surface in surfaces)
                {
                    if(surface?.State.Text is not { Length:>0 } key || !LcdAccess.Ready.ContainsKey(key)) continue;
                    // A copied panel can include the fallback label. Never paint an ambiguous match.
                    if(!lcdTargets.TryAdd(key,surface)) lcdTargets[key]=null;
                }
            }
            foreach(var (key,surface) in lcdTargets)
            {
                if(surface==null || surface.CurrentMaterialState!=LcdPanelRenderState.CustomRender ||
                    surface.RenderTarget is not { IsValid:true } target || surface.State.Content!=LcdPanelContent.TextAndImage ||
                    !LcdAccess.Ready.TryGetValue(key,out var slot) || LcdAccess.Read(key) is not { } graphics) continue;
                lock(slot)
                {
                    // Resubmit occasionally to cover culture changes and native target pool re-admission.
                    if(ReferenceEquals(graphics,slot.Submitted) && frame%30!=0) continue;
                }
                RenderLcd(surface,target,graphics);
                lock(slot)
                {
                    if(ReferenceEquals(slot.Graphics,graphics)) slot.Submitted=graphics;
                }
                if(!lcdLogged)
                {
                    lcdLogged=true;
                    LoaderRuntime.Log($"Submitted first LCD sprite frame to block {slot.Live.BlockId}, surface {slot.Live.Index}.");
                }
            }
        }
        catch(Exception ex)
        {
            lcdError=true;
            LoaderRuntime.Log($"LCD sprite output stopped for this world. HUD preview is still available. {ex.Message}");
            CloseLcdFrames();
        }
        finally { lcdTargets.Clear(); }
    }

    private static void RenderLcd(LcdPanelSurfaceContext surface,OffscreenRenderTarget target,LcdFrame graphics)
    {
        static ColorSRGB Tint(HudColor c)=>new(c.R,c.G,c.B,c.A);
        var size=surface.Definition.Resolution;
        if(surface.State.Orientation is LcdScreenOrientation.Deg90 or LcdScreenOrientation.Deg270)
            size=new(size.Y,size.X);
        var ui=RenderEngineComponent.Instance.RenderContracts.GetUISystem();
        using var batch=ui.CreateImmediateBatchFor(target,1,"SE2ML LCD");
        Span<HudPoint> points=stackalloc HudPoint[32];
        Span<QuadraticBezier2> edges=stackalloc QuadraticBezier2[32];
        bool clipped=false,empty=false;
        var background=new LcdSprite(LcdSpriteKind.Rectangle,0,size.Y/2f,size.X,size.Y,
            graphics.Background with { A=255 },Alignment:HudAlignment.Left);
        try
        {
            for(int index=-1;index<graphics.Sprites.Length;index++)
            {
                var sprite=index<0 ? background : graphics.Sprites[index];
                if(sprite.Kind is LcdSpriteKind.Clip or LcdSpriteKind.ClearClip)
                {
                    if(clipped) { batch.ScissorPop(); clipped=false; }
                    empty=false;
                    if(sprite.Kind==LcdSpriteKind.ClearClip) continue;
                    var min=new Vector2I(Math.Max((int)sprite.X,0),Math.Max((int)sprite.Y,0));
                    var max=new Vector2I(Math.Min((int)(sprite.X+sprite.Width),size.X),
                        Math.Min((int)(sprite.Y+sprite.Height),size.Y));
                    if(max.X<=min.X || max.Y<=min.Y) { empty=true;continue; }
                    batch.ScissorPush(new BoundingBox2I(min,max));
                    clipped=true;
                    continue;
                }
                if(empty) continue;
                var color=Tint(sprite.Color);
                if(sprite.Kind==LcdSpriteKind.Text)
                {
                    if(string.IsNullOrEmpty(sprite.Text)) continue;
                    var font=ui.GetFont(surface.State.Font);
                    if(font.EmSizePx<=0) continue;
                    float scale=30*(sprite.RotationOrScale>0 ? sprite.RotationOrScale : 1)/font.EmSizePx;
                    float width=font.MeasureString(sprite.Text.AsSpan()).X*scale;
                    float offset=sprite.Alignment switch { HudAlignment.Right=>width,HudAlignment.Center=>width/2,_=>0 };
                    batch.DrawString(font,new Vector2(sprite.X-offset,sprite.Y),color,sprite.Text,scale,true);
                    continue;
                }
                int count=sprite.Vertices(points);
                bool outline=sprite.Kind is LcdSpriteKind.Ring or LcdSpriteKind.Outline;
                for(int i=0;i<count;i++)
                {
                    var p=points[i]; var q=points[(i+1)%count];
                    var start=new Vector2(p.X,p.Y); var end=new Vector2(q.X,q.Y);
                    if(outline) batch.DrawLine(start,end,color,1,ignoreBounds:true);
                    else edges[i]=new QuadraticBezier2(start,end);
                }
                if(!outline && count>0) batch.DrawFill(edges[..count],color,ignoreBounds:true);
            }
        }
        finally { if(clipped) batch.ScissorPop(); }
    }
}