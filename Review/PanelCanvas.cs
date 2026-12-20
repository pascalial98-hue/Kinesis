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
