using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Kinesis;
internal enum PackAction { None,Close,Retry,Copy }

internal static class PackPanel
{
    // A passive toast on first install. Opening /kinesis promotes it to a
    // closable panel; dismissing that panel never cancels a background build.
    internal static PackAction Draw(PackProgress progress,KitIssue? error,string copy,bool requested)
    {
        var vp=ImGui.GetMainViewport();
        if(vp.WorkSize.X<1 || vp.WorkSize.Y<1)return PackAction.None;
        bool interactive=requested || error!=null;
        float s=Math.Min(Math.Clamp(ImGui.GetFontSize()/17f,.8f,1.8f),vp.WorkSize.X/500f);
        Vector2 size=new Vector2(466,error==null?102:154)*s;
        Vector2 at=Vector2.Round(vp.WorkPos+new Vector2((vp.WorkSize.X-size.X)*.5f,
            requested?(vp.WorkSize.Y-size.Y)*.5f:Math.Min(64*s,vp.WorkSize.Y*.1f)));
        Vector2 P(float x,float y)=>at+new Vector2(x,y)*s;
        ImGui.SetNextWindowViewport(vp.ID);
        ImGui.SetNextWindowPos(at,ImGuiCond.Always);
        ImGui.SetNextWindowSize(size,ImGuiCond.Always);
        var flags=ImGuiWindowFlags.NoDecoration|ImGuiWindowFlags.NoBackground|ImGuiWindowFlags.NoDocking|
            ImGuiWindowFlags.NoMove|ImGuiWindowFlags.NoSavedSettings|ImGuiWindowFlags.NoScrollWithMouse|
            ImGuiWindowFlags.NoFocusOnAppearing|ImGuiWindowFlags.NoNav;
        if(!interactive)flags|=ImGuiWindowFlags.NoInputs;
        bool open=ImGui.Begin("###KinesisPrepare",flags);
        try
        {
            if(!open)return PackAction.None;
            var draw=ImGui.GetWindowDrawList();
            var font=ImGui.GetFont();
            const uint yellow=0xff30d6ff,white=0xfff4f4f4,muted=0xffc8c7c4,baseInk=0xff1c1e20;
            uint accent=error==null?yellow:0xff7087ff;
            void Text(float x,float y,float em,string text,uint color)=>draw.AddText(font,s*em,P(x,y),color,text);
            bool Button(string id,float x,float y,float w,float h)
            {
                ImGui.SetCursorScreenPos(P(x,y));
                bool pressed=ImGui.InvisibleButton(id,new Vector2(w,h)*s);
                if(ImGui.IsItemHovered())ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                return pressed;
            }
            draw.AddRectFilled(at,at+size,0xfb222120);
            draw.AddRectFilled(at,at+new Vector2(5*s,size.Y),accent);
            for(int i=0;i<3;i++)
                draw.AddLine(P(23+7*i,34),P(30+7*i,17),accent,4*s);
            Text(54,16,19,"KINESIS",white);
            Text(148,17,16,"律动",muted);
            if(interactive)
            {
                if(Button("##closeAssets",426,6,34,34))return PackAction.Close;
                uint color=ImGui.IsItemHovered()?accent:white;
                draw.AddLine(P(437,17),P(449,29),color,1.7f*s);
                draw.AddLine(P(449,17),P(437,29),color,1.7f*s);
            }
            if(error==null)
            {
                string phase=progress.Step switch
                {
                    PackStep.Check=>"正在检查本地资源",
                    PackStep.Unpack=>"正在解压动作资源",
                    PackStep.Restore=>"正在还原动作和贴图",
                    PackStep.Verify=>"正在校验资源",
                    _=>"正在加载套装"
                };
                Text(23,51,17,phase,white);
                Text(205,53,14,"暂用游戏原生动作",muted);
                var label=progress.Percent+"%";
                Text(444-19*ImGui.CalcTextSize(label).X/ImGui.GetFontSize(),49,19,label,accent);
                draw.AddRectFilled(P(23,80),P(444,86),0xff4e4d4b);
                if(progress.Percent>0)draw.AddRectFilled(P(23,80),P(23+4.21f*progress.Percent,86),accent);
            }
            else
            {
                Text(24,51,18,error.Code+"  "+error.Summary,accent);
                Text(24,78,15,error.Advice,white);
                if(Button("##retryAssets",23,107,109,32))return PackAction.Retry;
                draw.AddRectFilled(P(23,107),P(132,139),ImGui.IsItemHovered()?white:accent);
                Text(60,114,16,"重试",baseInk);
                if(Button("##copyAssets",147,107,200,32))return PackAction.Copy;
                Text(156,114,16,copy,ImGui.IsItemHovered()?accent:white);
            }
            return PackAction.None;
        }
        finally{ImGui.End();}
    }
}
