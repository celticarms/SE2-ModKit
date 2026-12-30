using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.EngineComponents;
using Keen.VRage.Render.Contracts;

namespace SE2ML.Native;

internal static class BillboardRenderer
{
    internal static void Draw(List<DrawShape> shapes,CameraInfo camera)
    {
        var project=new BillboardProjection(camera);
        Span<Vector2> points=stackalloc Vector2[12];
        // ImmediateDrawBatch submits on disposal. Keep this layer below the game's menus.
        using var batch=RenderEngineComponent.Instance.RenderContracts.GetUISystem()
            .CreateImmediateMainViewBatch(UISystem.SORT_LAYER_GAME+1,"SE2ML billboards");
        static ColorSRGB Color(HudColor c) => new(c.R,c.G,c.B,c.A);
        void Fill(ReadOnlySpan<Vector2> vertices,HudColor color)
        {
            Span<QuadraticBezier2> edges=stackalloc QuadraticBezier2[12];
            int count=vertices.Length;
            for(int i=0;i<count;i++) edges[i]=new QuadraticBezier2(vertices[i],vertices[(i+1)%count]);
            batch.DrawFill(edges[..count],Color(color));
        }
        BillboardTextureMapper.Fill? fill=null;
        int budget=BillboardTextureMapper.FrameBudget;
        foreach(var item in shapes)
        {
            if(item.Texture!=null)
            {
                BillboardTextureMapper.Draw(project,item,ref budget,fill ??=Fill);
                continue;
            }
            int count=project.Clip(item,points,out float width);
            if(count==2) batch.DrawLine(points[0],points[1],Color(item.Color),width);
            else if(count>2) Fill(points[..count],item.Color);
        }
    }
}
