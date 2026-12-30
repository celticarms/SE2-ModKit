namespace SE2ML;

/// <summary>Normalized coordinates. (0,0) is the upper-left edge and (1,1) the lower-right edge.</summary>
public readonly record struct TextureUv(float U,float V);

/// <summary>An immutable in-memory, row-major, straight-alpha sRGB icon. Reuse it across frames.</summary>
public sealed class BillboardTexture
{
    private readonly HudColor[] pixels;
    public int Width { get; }
    public int Height { get; }
    public BillboardTexture(int width,int height,ReadOnlySpan<HudColor> pixels)
    {
        if(width is <1 or >256) throw new ArgumentOutOfRangeException(nameof(width));
        if(height is <1 or >256) throw new ArgumentOutOfRangeException(nameof(height));
        if(pixels.Length!=width*height) throw new ArgumentException("Expected one color per texel.",nameof(pixels));
        Width=width;
        Height=height;
        this.pixels=pixels.ToArray();
    }
    internal HudColor At(int x,int y) => pixels[y*Width+x];
}

public sealed partial class ModContext
{
    /// <summary>Draw in top-left, top-right, bottom-right, bottom-left order. Reverse UV edges to flip.</summary>
    public void DrawTexturedBillboard(WorldPoint a,WorldPoint b,WorldPoint c,WorldPoint d,
        BillboardTexture texture,HudColor tint,TextureUv topLeft=default,TextureUv? bottomRight=null)
    {
        ArgumentNullException.ThrowIfNull(texture);
        ClientAccess.AddShape(this,new(DrawKind.Quad,a,b,c,d,tint)
        {
            Texture=texture, UvA=topLeft, UvC=bottomRight ?? new TextureUv(1,1)
        });
    }

    /// <summary>Draw a world triangle using a separate UV at each vertex.</summary>
    public void DrawTexturedTriangle(WorldPoint a,WorldPoint b,WorldPoint c,BillboardTexture texture,
        HudColor tint,TextureUv uvA,TextureUv uvB,TextureUv uvC)
    {
        ArgumentNullException.ThrowIfNull(texture);
        ClientAccess.AddShape(this,new(DrawKind.Triangle,a,b,c,default,tint)
        {
            Texture=texture, UvA=uvA, UvB=uvB, UvC=uvC
        });
    }
}
