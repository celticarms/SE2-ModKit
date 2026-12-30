using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace SE2ML;

public enum LcdSpriteKind { Text,Rectangle,Outline,Ellipse,Ring,Triangle,Clip,ClearClip }

/// <summary>LCD pixel coordinates, positive Y down. Shapes use centre Y and radians, text uses top Y and font scale.
/// Clip coordinates identify the upper left corner. ClearClip resets the clip to the panel.</summary>
public readonly record struct LcdSprite(LcdSpriteKind Kind,float X,float Y,float Width,float Height,HudColor Color,
    float RotationOrScale=0,HudAlignment Alignment=HudAlignment.Center,string? Text=null)
{
    internal bool Valid()
    {
        if(!Enum.IsDefined(Kind) || !Enum.IsDefined(Alignment) ||
            !(MathF.Abs(X)<=65536 && MathF.Abs(Y)<=65536 && MathF.Abs(RotationOrScale)<=65536 &&
              Width>=0 && Width<=65536 && Height>=0 && Height<=65536)) return false;
        return Kind switch {
            LcdSpriteKind.Text => Text is { Length:<=4096 } && RotationOrScale is >=0 and <=32,
            LcdSpriteKind.ClearClip or LcdSpriteKind.Clip => Text==null,
            _ => Text==null && Width>0 && Height>0
        };
    }

    // Generate a convex boundary in panel space. The same points drive native fills and outlines.
    internal int Vertices(Span<HudPoint> points)
    {
        float cos=MathF.Cos(RotationOrScale),sin=MathF.Sin(RotationOrScale),w=Width/2,h=Height/2;
        float cx=X+(Alignment switch { HudAlignment.Left=>w,HudAlignment.Right=>-w,_=>0 }),cy=Y;
        HudPoint At(float x,float y) => new(cx+cos*x-sin*y,cy+sin*x+cos*y);
        switch(Kind)
        {
            case LcdSpriteKind.Rectangle:
            case LcdSpriteKind.Outline:
                points[0]=At(-w,-h); points[1]=At(w,-h); points[2]=At(w,h); points[3]=At(-w,h);
                return 4;
            case LcdSpriteKind.Triangle:
                points[0]=At(0,-h); points[1]=At(w,h); points[2]=At(-w,h);
                return 3;
            case LcdSpriteKind.Ellipse:
            case LcdSpriteKind.Ring:
                for(int i=0;i<32;i++)
                {
                    float angle=i*MathF.Tau/32;
                    points[i]=At(w*MathF.Cos(angle),h*MathF.Sin(angle));
                }
                return 32;
            default: return 0;
        }
    }
}

internal sealed record LcdFrame(HudColor Background,ImmutableArray<LcdSprite> Sprites);

internal static class LcdAccess
{
    // Only the server observer may publish a slot here, after its marker reached the native panel.
    internal static readonly ConcurrentDictionary<string,SurfaceAccess.Slot> Ready=new(StringComparer.Ordinal);

    internal static LcdFrame? Read(string key)
    {
        if(!Ready.TryGetValue(key,out var slot)) return null;
        lock(slot)
        {
            if(slot.Label!=key || slot.Owner==null || !slot.Owns(slot.Owner) || !OwnershipAccess.CanEdit(slot.Live.BlockId))
                return null;
            return slot.Graphics;
        }
    }
}

internal static partial class ClientAccess
{
    internal static HudPoint? Measure(ModContext owner,SurfaceAccess.Slot slot,string text,float scale)
    {
        if(owner!=drawing) return null;
        Func<string,float,HudPoint?>? measure;
        lock(slot) measure=slot.Measure;
        return measure?.Invoke(text,scale);
    }
}

public sealed partial class ModContext
{
    /// <summary>Measure text with the LCD's native font. Only available during a client frame.</summary>
    public HudPoint? MeasureLcdText(long blockId,int index,string text,float scale=1)
    {
        ArgumentNullException.ThrowIfNull(text);
        if(text.Length>100000 || !float.IsFinite(scale) || scale<=0 || scale>32 || JobStopping.IsCancellationRequested ||
            !SurfaceAccess.Slots.TryGetValue((blockId,index),out var slot)) return null;
        return ClientAccess.Measure(this,slot,text,scale);
    }

    /// <summary>Queue an immutable local frame for a claimed blank panel. The native LCD retains a small
    /// fallback label until release. A queued frame may await power, visibility, or a render target.</summary>
    public bool TryDrawTextSurface(TextSurfaceInfo expected,HudColor background,IEnumerable<LcdSprite> sprites)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(sprites);
        if(!expected.ClaimedByThisMod || expected.Settings.Text.Length!=0 ||
            !SurfaceAccess.Slots.TryGetValue((expected.BlockId,expected.Index),out var slot)) return false;
        var batch=ImmutableArray.CreateBuilder<LcdSprite>();
        int characters=0;
        foreach(var sprite in sprites)
        {
            if(batch.Count>=512 || !sprite.Valid() || (characters+=sprite.Text?.Length ?? 0)>16384) return false;
            batch.Add(sprite);
        }
        lock(slot)
        {
            if(!slot.Owns(this) || !OwnershipAccess.CanEdit(expected.BlockId) || slot.Lease!=expected.Lease ||
                expected.Settings!=slot.WriterSettings) return false;
            if(slot.Label==null)
            {
                // A local renderer must pair two different native scene instances. Use only a claimed blank
                // surface, leave existing names untouched and let an external edit cancel the pairing.
                slot.Label=$"SE2ML LCD {expected.BlockId}/{expected.Index} {Guid.NewGuid():N}";
                slot.Draft=expected.Settings with { ShowText=true };
            }
            slot.Graphics=new(background,batch.ToImmutable());
            return true;
        }
    }
}
