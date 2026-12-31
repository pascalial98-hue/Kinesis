using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Kinesis;

// Draw into the host window only. Texture wraps are borrowed afresh on each visible frame.
internal sealed class PanelCanvas:IPageCanvas
{
    private ImDrawListPtr list;
    private ImTextureID atlas;
    private Vector2 anchor;
    private float pixels;
    private readonly PanelArt art;
    internal PanelCanvas()=>art=new(this);
    internal void Render(ImTextureID controls,Vector2 origin,float scale,
        PanelModel model,PanelPrefs settings,NowPlaying live,Zone focus)
    {
        list=ImGui.GetWindowDrawList();atlas=controls;anchor=origin;pixels=scale;
        try
        {
            art.Paint(model,settings,live);
            if(model.Can(focus,settings))
            {
                var r=PanelModel.Bounds(focus);
                var tl=At(r.X,r.Y);var br=At(r.Right,r.Bottom);
                list.AddRect(tl+Vector2.One,br-Vector2.One,0xff1b1b1b,0,ImDrawFlags.None,2*scale);
                list.AddRect(tl+new Vector2(3),br-new Vector2(3),0xff56d4ff,0,ImDrawFlags.None,1.5f*scale);
            }
        }
        finally {list=default;atlas=default;}
    }
    // Beveled K mark in the active palette. The same silhouette takes over
    // the moving window as the frame contracts around it.
    internal static void Badge(Vector2 origin,Vector2 size,PanelPrefs prefs,float alpha,bool hot,bool alert)
    {
        var draw=ImGui.GetWindowDrawList();
        uint accent=!prefs.ShowTheme?0xEEF0F1u:prefs.Rossi?0xFF4855u:prefs.Zhuang?0x55EAC1u:prefs.Gilberta?0xFF5748u:0xFFD32Eu;
        float unit=Math.Min(size.X,size.Y)/54;
        float cut=unit*8;
        void Plate(float inset,uint color)
        {
            var a=origin+new Vector2(inset);
            var b=origin+size-new Vector2(inset);
            draw.PathLineTo(new(a.X+cut,a.Y));draw.PathLineTo(new(b.X,a.Y));
            draw.PathLineTo(new(b.X,b.Y-cut));draw.PathLineTo(new(b.X-cut,b.Y));
            draw.PathLineTo(new(a.X,b.Y));draw.PathLineTo(new(a.X,a.Y+cut));
            draw.PathFillConvex(Packed(color,alpha));
        }
        Plate(0,hot?0xffffff:accent);
        Plate(1.5f*unit,hot?0x31373Bu:0x191C20u);
        var center=origin+size*.5f;
        Vector2 K(float x,float y)=>center+new Vector2(x-22.5f,y-17.5f)*(unit*(hot?.81f:.75f));
        uint ink=Packed(accent,alpha);
        draw.AddQuadFilled(K(0,31),K(12,1),K(22,1),K(10,31),ink);
        draw.AddQuadFilled(K(14,18),K(32,1),K(45,1),K(24,19),ink);
        draw.AddQuadFilled(K(15,20),K(27,20),K(37,31),K(23,31),ink);
        var foot=origin+new Vector2(5*unit,size.Y-7*unit);
        for(int i=0;i<3;i++)
        {
            var a=foot+new Vector2(5*i*unit,0);
            draw.AddQuadFilled(a,a+new Vector2(2,0)*unit,a+new Vector2(0,4)*unit,a+new Vector2(-2,4)*unit,ink);
        }
        if(alert)draw.AddCircleFilled(origin+new Vector2(size.X-7*unit,7*unit),3*unit,Packed(0xFF634C,alpha));
    }
    private Vector2 At(float x,float y)=>anchor+new Vector2(x,y)*pixels;
    private static uint Packed(uint rgb,float opacity)=>
        ((uint)MathF.Round(255*opacity)<<24) | ((rgb & 0xff)<<16) | (rgb & 0xff00) | (rgb>>16);
    public void Image(Slab src,Slab dst,float opacity,uint tint)
    {
        Vector2 size=new(Sheet.W,Sheet.H);
        var a=new Vector2(src.X,src.Y)/size;
        var b=new Vector2(src.Right,src.Bottom)/size;
        list.AddImage(atlas,At(dst.X,dst.Y),At(dst.Right,dst.Bottom),a,b,Packed(tint,opacity));
    }
    public void Fill(Slab dst,uint rgb,float opacity)=>
        list.AddRectFilled(At(dst.X,dst.Y),At(dst.Right,dst.Bottom),Packed(rgb,opacity));
}
