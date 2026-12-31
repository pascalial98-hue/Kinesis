using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Kinesis;

public sealed unsafe partial class Plugin
{
    private readonly PanelModel menu=new();
    private readonly PanelCanvas surface=new();
    private bool savePending,positioned,reportedSurface;
    private Vector2 menuAt,iconAt,lastWorkPos,iconGrab;
    private bool folded,iconPlaced,iconDragged,hadAlert;
    private float fold;
    private float loadingFor;
    private string ShareLabel {get;set;}="待命";
    private byte shareBadge=0;
    private const float ShareLeft=432,ShareRight=778;
    private const string ShareTitle="Lightless待机动作同步";
    private const string ShareName=ShareTitle+"（实验）";
    private const string ShareJoinWarning="开启后，本机待机动作衔接可能出现短暂停顿或跳变。";
    private const string ShareLoopWarning="从第二轮起，双方都没有待机特效和音效。";
    private const string ShareScope="发送角色支持与本机动作相同的 14 种体型，好友的角色种族不限。";
    private const string ShareTooltip=ShareName+"\n"+ShareJoinWarning+"\n"+ShareLoopWarning+
        "\n\n"+ShareScope+"\n四套动作共用此开关，需 Penumbra 个人合集和 Lightless Sync。"+
        "\n跟随当前套组和游戏站姿 01–06（高地之民男性 01–04）。可用「变换姿势」切换。"+
        "\n本人按「站立等待」计时，好友按游戏站姿播放。音量跟随游戏设置。"+
        "\n状态仅代表本机。资源可能同步给多个配对方，关闭后对方仍保留已收到的文件。";
    private static readonly string[] ShareBadges=["","同步 · 01","同步 · 02","同步 · 03","同步 · 04","同步 · 05","同步 · 06"];
    private Vector2 shareGrab;
    private bool shareDragged;
    private void ShareButton(Vector2 origin,float scale,PanelPrefs prefs)
    {
        Vector2 At(float x,float y)=>origin+new Vector2(x,y)*scale;
        ImGui.SetCursorScreenPos(At(ShareLeft,6));
        bool clicked=ImGui.InvisibleButton("##KinesisLL03",new Vector2(ShareRight-ShareLeft,40)*scale);
        // The longer title occupies part of the previous drag strip.
        if(ImGui.IsItemActivated())
        {
            shareGrab=ImGui.GetIO().MousePos-origin;
            shareDragged=false;
        }
        bool dragging=ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left);
        if(dragging && ImGui.IsMousePosValid())
        {
            shareDragged=true;
            menuAt=ImGui.GetIO().MousePos-shareGrab;
        }
        if(clicked && !shareDragged)
        {
            config.ShareIdle03=!config.ShareIdle03;
            ShareLabel=config.ShareIdle03?"待命":"已关闭";
            Save();
        }
        bool hover=ImGui.IsItemHovered(),on=config.ShareIdle03;
        if(dragging)ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        else if(hover)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip(ShareTooltip);
        }
        var draw=ImGui.GetWindowDrawList();
        var font=ImGui.GetFont();
        void Caption(string text,float x,float y,float width,float size,uint color)
        {
            float em=ImGui.CalcTextSize(text).X/ImGui.GetFontSize();
            size=Math.Min(size,width/MathF.Max(1,em));
            draw.AddText(font,size*scale,At(x+(width-em*size)*.5f,y-size*.5f),color,text);
        }
        uint mark=on?0xff2ed3ffu:0xffb6b7b9u;
        draw.AddRectFilled(At(ShareLeft,6),At(ShareRight,46),hover?0xff4a4947u:0xff373635u);
        draw.AddRectFilled(At(ShareLeft,6),At(ShareLeft+4,46),mark);
        Caption(ShareTitle,444,26,176,17,0xffffffff);
        draw.AddRectFilled(At(626,15),At(670,37),0xff60c9ffu);
        Caption("实验",629,26,38,15,0xff17191au);
        draw.AddRectFilled(At(682,15),At(683,37),0x40ffffff);
        Caption(on?ShareLabel:"已关闭",689,26,82,15,mark);
        if(on)draw.AddRectFilled(At(ShareLeft,44),At(ShareRight,46),mark);
        if(on && prefs.ShowTheme && prefs.Idle && !menu.Gearsets.Open &&
           menu.Reveal>=.999f && shareBadge is >=1 and <=6)
        {
            draw.AddRectFilled(At(1105,544),At(1208,576),0xff252423);
            Caption(ShareBadges[shareBadge],1109,560,95,16,mark);
        }
    }
    private static readonly string[] RegionIds=Enum.GetNames<Zone>().Select(x=>"##kinesis-"+x).ToArray();
    private static readonly string[] GearIds=Enumerable.Range(0,GearsetPage.Last+1).Select(x=>"##kinesis-gear-"+x).ToArray();
    private void ReadGearsets()
    {
        var page=menu.Gearsets;
        page.Owner=HasGearsetOwner;
        var n=page.Owner?CurrentGearset:0;
        page.Equipped=n is >=1 and <=GearsetPage.Slots?n:0;
        if(!page.Open)return;
        if(!page.Loaded || page.Version!=RulesVersion)
        {
            page.Loaded=true;
            page.Version=RulesVersion;
            page.Rules=GearRules;
            page.Start=0;
            page.Edit(-1);
        }
        page.Conflict=page.Owner?RuleConflict(page.Editing,page.Entry):-1;
    }
    private void GearsetAction(int id)
    {
        var page=menu.Gearsets;
        if(!page.Can(id))return;
        bool confirm=page.Confirm;
        page.Confirm=false;
        switch(id)
        {
            case GearsetPage.CurrentButton:
                page.Entry=(string.IsNullOrWhiteSpace(page.Entry)?"":page.Entry+",")+page.Equipped;
                page.Revision++;
                break;
            case GearsetPage.Back:page.Toggle();return;
            case GearsetPage.Add:page.Edit(-1);break;
            case GearsetPage.Prev:page.Start-=GearsetPage.Rows;break;
            case GearsetPage.Next:page.Start+=GearsetPage.Rows;break;
            case GearsetPage.Clear:
                if(!confirm){page.Confirm=true;return;}
                DeleteRule(page.Editing);
                break;
            case GearsetPage.Save:
                int index=page.Editing<0?page.Rules.Count:page.Editing;
                if(SaveRule(page.Editing,page.Entry,page.Target))
                {
                    ReadGearsets();
                    if(index<page.Rules.Count)page.Edit(index);
                }
                break;
            case < GearsetPage.FirstKit:page.Edit(page.Start+id-GearsetPage.FirstRow);break;
            default:page.Target=Catalog.Kits[id-GearsetPage.FirstKit].Id;break;
        }
        ReadGearsets();
    }
    private static void GearsetInput(GearsetPage page,float width,float height)
    {
        // Reject invalid text as a whole. Filtering or truncating "1000"
        // to "100" could silently edit a different binding.
        ImGui.SetNextItemWidth(width);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(10,MathF.Max(1,(height-ImGui.GetFontSize())*.5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding,0f);
        ImGui.PushStyleColor(ImGuiCol.FrameBg,0xfff4f4f2u);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered,0xffe7eaeau);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive,0xffffffffu);
        ImGui.PushStyleColor(ImGuiCol.Text,0xff20201du);
        ImGui.PushStyleColor(ImGuiCol.TextSelectedBg,0xff80d7ffu);
        try
        {
            ImGui.PushID(page.Revision);
            try
            {
                if(ImGui.InputText("##kinesis-gearset-number",ref page.Entry,4096,ImGuiInputTextFlags.AutoSelectAll))
                    page.Confirm=false;
            }
            finally{ImGui.PopID();}
        }
        finally{ImGui.PopStyleColor(5);ImGui.PopStyleVar(2);}
    }
    private void GearsetButtons(Vector2 origin,float scale)
    {
        var page=menu.Gearsets;
        page.Hot=0;
        for(int id=1;id<=GearsetPage.Last;id++)
        {
            if(!page.Can(id))continue;
            var box=GearsetPage.Bounds(id);
            ImGui.SetCursorScreenPos(origin+new Vector2(box.X,box.Y)*scale);
            bool hit=ImGui.Button(GearIds[id],new Vector2(box.W,box.H)*scale);
            if(ImGui.IsItemFocused() && ImGui.GetIO().NavVisible)page.Hot=id;
            if(ImGui.IsItemHovered() || ImGui.IsItemActive())
            {
                page.Hot=id;ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
            if(!hit)continue;
            GearsetAction(id);
            break;
        }
    }
    private PanelPrefs Presentation()=>new(config.KitChosen,config.Enabled,config.InertialTravel,
        config.Idle,config.IdleSeconds,config.Volume,config.HeightCm,config.Kit switch
        {
            Catalog.GilbertaId=>PanelTheme.Gilberta,
            Catalog.ZhuangId=>PanelTheme.Zhuang,
            Catalog.RossiId=>PanelTheme.Rossi,
            _=>PanelTheme.Kelubi
        },loadingKit,config.ThunderEnabled,config.SkipEnabled);

    private void FlushChoice()
    {
        if(!savePending)return;
        pi.SavePluginConfig(config);
        savePending=false;
    }
    private void ClosePanel()
    {
        panel=false;loadingFor=0;
        folded=iconDragged=false;fold=0;
        FlushChoice();
    }

    private void Accept(PanelPrefs before,PanelPrefs after,bool dragging)
    {
        if(after!=before)
        {
            if(before.Theme!=after.Theme)
            {
                FlushChoice();
                ChooseKit(after.Rossi?Catalog.RossiId:after.Zhuang?Catalog.ZhuangId:after.Gilberta?Catalog.GilbertaId:Catalog.DefaultId);
                return;
            }
            config.KitChosen=after.Chosen;
            config.Enabled=after.Enabled;
            config.InertialTravel=after.Inertia;
            config.Idle=after.Idle;
            config.ThunderEnabled=after.ThunderEnabled;
            config.SkipEnabled=after.SkipEnabled;
            config.IdleSeconds=after.Delay;
            config.Volume=after.Volume;
            if(before.Height!=after.Height)config.HeightCm=after.Height;
            if(before.Enabled!=after.Enabled || before.Idle!=after.Idle || before.Inertia!=after.Inertia || before.ThunderEnabled!=after.ThunderEnabled || before.SkipEnabled!=after.SkipEnabled)
            {
                Save();savePending=false;
            }
            else savePending=true;
        }
        if(!dragging)FlushChoice();
    }

    private KitIssue? copyTarget;
    private bool copyOk;
    private long copyUntil;
    private string CopyLabel(KitIssue report)=>copyTarget==report && Environment.TickCount64<copyUntil
        ?copyOk?"已复制，可粘贴反馈":"复制失败，点击重试":"复制诊断信息";
    private void CopyReport(KitIssue report)
    {
        try { WriteReport(report.Report);copyOk=true; }
        catch(Exception){copyOk=false;}
        copyTarget=report;
        copyUntil=Environment.TickCount64+2500;
    }
    // Separate row below the artwork. Never cover the kit selector, editor or master switch.
    private void IssueBar(KitIssue report,Vector2 origin,float scale,bool interactive=true)
    {
        var draw=ImGui.GetWindowDrawList();
        var font=ImGui.GetFont();
        var top=origin+new Vector2(0,PanelModel.H*scale);
        Vector2 At(float x,float y)=>top+new Vector2(x,y)*scale;
        draw.AddRectFilled(top,At(PanelModel.W,PanelModel.AlertHeight),0xff202123);
        draw.AddRectFilled(top,At(7,PanelModel.AlertHeight),0xff5683ff);
        draw.AddRectFilled(At(21,19),At(98,61),0xff38363e);
        draw.AddText(font,22*scale,At(39,28),0xff779aff,report.Code);
        draw.AddText(font,20*scale,At(116,14),0xffffffff,report.Summary);
        draw.AddText(font,17*scale,At(116,45),0xffdbdbdb,report.Advice);
        var button=At(1015,16);
        uint color=0xffe3e9e9u;
        if(interactive)
        {
            ImGui.SetCursorScreenPos(button);
            if(ImGui.Button("##KinesisReport",new Vector2(222,48)*scale))CopyReport(report);
            if(ImGui.IsItemHovered()){color=0xffffffffu;ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);}
            if(ImGui.IsItemActive())color=0xffcfd3d3u;
        }
        draw.AddRectFilled(button,At(1237,64),color);
        string label=CopyLabel(report);
        draw.AddText(font,19*scale,At(1126-9.5f*label.Length,30),0xff1b1c1d,label);
        if(interactive && ImGui.IsItemFocused() && ImGui.GetIO().NavVisible)
            draw.AddRect(button-2*scale*Vector2.One,At(1239,66),0xff5683ff,0,ImDrawFlags.None,2*scale);
    }
    // Keep a usable piece of either drag strip, excluding both title buttons.
    // All coordinates are in main-viewport pixels, even when the game window moves.
    private void PlacePanel(Vector2 start,Vector2 work,Vector2 size,float scale,float side,bool alert)
    {
        if(positioned)
        {
            menuAt+=start-lastWorkPos;
            iconAt+=start-lastWorkPos;
        }
        else
        {
            menuAt=start+.5f*(work-size);
            positioned=true;
        }
        lastWorkPos=start;
        var minimize=PanelModel.Bounds(Zone.Minimize);
        const float grip=80;
        var visible=new Vector2(grip,PanelModel.Top*.5f)*scale;
        var min=start+visible-new Vector2(minimize.X,PanelModel.Top)*scale;
        var max=start+work-visible;
        menuAt=Vector2.Clamp(menuAt,min,Vector2.Max(min,max));
        // Bring a newly arrived diagnostic and its copy button into view once.
        if(alert && !hadAlert)menuAt=Vector2.Clamp(menuAt,start,start+Vector2.Max(Vector2.Zero,work-size));
        hadAlert=alert;
        if(!iconPlaced && fold==0)
            iconAt=menuAt+new Vector2(minimize.X+minimize.W/2,minimize.H/2)*scale-new Vector2(side/2);
        iconAt=Vector2.Clamp(iconAt,start,start+Vector2.Max(Vector2.Zero,work-new Vector2(side)));
    }

    private void FloatingButton(Vector2 origin,float side)
    {
        var io=ImGui.GetIO();
        bool clicked=ImGui.InvisibleButton("##KinesisRestore",new Vector2(side));
        if(ImGui.IsItemActivated())
        {
            iconGrab=io.MousePos-origin;
            iconDragged=false;
        }
        bool held=ImGui.IsItemActive();
        if(held && ImGui.IsMouseDragging(ImGuiMouseButton.Left) && ImGui.IsMousePosValid())
        {
            iconDragged=iconPlaced=true;
            iconAt=io.MousePos-iconGrab;
        }
        if(clicked && !iconDragged)folded=false;
        bool hot=ImGui.IsItemHovered() || held;
        if(hot)ImGui.SetMouseCursor(held && iconDragged?ImGuiMouseCursor.ResizeAll:ImGuiMouseCursor.Hand);
        PanelCanvas.Badge(origin,new Vector2(side),Presentation(),1,hot,issue!=null);
    }

    private void FoldFrame(ImTextureID controls,Vector2 origin,Vector2 extent,float scale,float t,KitIssue? alert)
    {
        var p=Presentation();
        menu.RestPointer();
        menu.Advance(ImGui.GetIO().DeltaTime,p,Zone.None);
        float blend=Math.Clamp((t-.64f)/.28f,0,1);
        if(blend<1)
        {
            // Paint the draft and diagnostic as artwork, without registering any live controls.
            menu.Gearsets.Preview=true;
            try{surface.Render(controls,origin,scale,menu,p,Activity(),Zone.None);}
            finally{menu.Gearsets.Preview=false;}
            if(alert!=null)IssueBar(alert,origin,scale,false);
        }
        if(blend>0)PanelCanvas.Badge(origin,extent,p,blend*blend*(3-2*blend),false,alert!=null);
    }

    private void ThemedPanel(ImTextureID controls)
    {
        var viewport=ImGui.GetMainViewport();
        if(viewport.WorkSize.X<=0 || viewport.WorkSize.Y<=0)return;
        var io=ImGui.GetIO();
        var alert=issue;
        var work=viewport.WorkSize;
        float font=ImGui.GetFontSize();
        float normal=PanelModel.WindowScale(font,work.X,work.Y);
        float scale=alert==null?normal:PanelModel.WindowScale(font,work.X,work.Y,true);
        float height=PanelModel.H+(alert==null?0:PanelModel.AlertHeight);
        Vector2 size=new(MathF.Ceiling(PanelModel.W*scale),MathF.Ceiling(height*scale));
        float side=Math.Clamp(MathF.Round(54*normal),40,80);
        PlacePanel(viewport.WorkPos,work,size,scale,side,alert!=null);
        fold=Math.Clamp(fold+Math.Clamp(io.DeltaTime,0,.1f)*(folded?1/.22f:-1/.25f),0,1);
        float t=fold*fold*(3-2*fold);
        // Uniform scale keeps portraits and type in proportion until the square badge takes over.
        float ratio=float.Lerp(1,side/size.X,t);
        Vector2 extent=Vector2.Max(new Vector2(side),Vector2.Round(size*ratio));
        Vector2 center=Vector2.Lerp(menuAt+size*.5f,iconAt+new Vector2(side*.5f),t);
        // Prevent ImGui multi-viewport mode from creating a separate OS window off the edge.
        ImGui.SetNextWindowViewport(viewport.ID);
        ImGui.SetNextWindowSize(extent,ImGuiCond.Always);
        ImGui.SetNextWindowPos(center-extent*.5f,ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize,0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding,0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,Vector2.Zero);
        try
        {
            const ImGuiWindowFlags flags=ImGuiWindowFlags.NoDecoration|ImGuiWindowFlags.NoDocking|
                ImGuiWindowFlags.NoSavedSettings|ImGuiWindowFlags.NoMove|ImGuiWindowFlags.NoBackground|
                ImGuiWindowFlags.NoScrollWithMouse;
            bool active=ImGui.Begin("Kinesis · 律动###KinesisLibrary",flags);
            try
            {
                if(!active)return;
                Vector2 origin=ImGui.GetWindowPos();
                if(fold>0)
                {
                    // No full-size hidden buttons, text input or stale hit areas while folded.
                    if(fold==1)FloatingButton(origin,side);
                    else FoldFrame(controls,origin,extent,scale*ratio,t,alert);
                    return;
                }
                var pointer=(io.MousePos-origin)/scale;
                if(ImGui.IsWindowHovered())menu.Aim(pointer.X,pointer.Y);
                else menu.RestPointer();
                var before=Presentation();
                ReadGearsets();
                bool edit=menu.Gearsets.Open;
                var prefs=before;
                bool dragging=false;
                Zone over=Zone.None,focus=Zone.None;
                var link=PanelModel.Bounds(Zone.Gearsets);
                void DragHeader(string id,float x,float width)
                {
                    ImGui.SetCursorScreenPos(origin+new Vector2(x,0)*scale);
                    ImGui.InvisibleButton(id,new Vector2(width,PanelModel.Top)*scale);
                    if(ImGui.IsItemActivated() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                        menuAt=viewport.WorkPos+.5f*(viewport.WorkSize-size);
                    else if(ImGui.IsItemActive() && !ImGui.IsItemActivated())menuAt+=io.MouseDelta;
                    if(ImGui.IsItemHovered()||ImGui.IsItemActive())ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
                }
                DragHeader("##KinesisMove",0,ShareLeft);
                DragHeader("##KinesisMoveEnd",link.Right,PanelModel.Bounds(Zone.Minimize).X-link.Right);
                if(ImGui.IsWindowFocused() && !ImGui.IsAnyItemActive() && ImGui.IsKeyPressed(ImGuiKey.Escape,false))
                    menu.Escape();
                for(Zone z=Zone.Close;z<Zone.Count;z++)
                {
                    if(failed && z is Zone.Pick or Zone.PickGilberta or Zone.PickZhuang or Zone.PickRossi)continue;
                    if(!menu.Can(z,prefs))continue;
                    var box=PanelModel.Bounds(z);
                    ImGui.SetCursorScreenPos(origin+new Vector2(box.X,box.Y)*scale);
                    // Use native hit testing, active-item capture and keyboard focus. The
                    // opaque art pass below replaces the host's generic button chrome.
                    bool hit=ImGui.Button(RegionIds[(int)z],new Vector2(box.W,box.H)*scale);
                    bool mouse=ImGui.IsItemHovered(),held=ImGui.IsItemActive();
                    bool key=ImGui.IsItemFocused() && io.NavVisible;
                    if(key)focus=z;
                    bool slider=z is Zone.DelayTrack or Zone.VolumeTrack or Zone.HeightTrack;
                    if(mouse||held)
                    {
                        over=z;
                        ImGui.SetMouseCursor(slider?ImGuiMouseCursor.ResizeEw:ImGuiMouseCursor.Hand);
                    }
                    if(slider)
                    {
                        if(held && ImGui.IsMouseDown(ImGuiMouseButton.Left))
                        {
                            dragging=true;
                            prefs=menu.Drag(z,prefs,pointer.X);
                        }
                        else if(key)
                        {
                            if(ImGui.IsKeyPressed(ImGuiKey.LeftArrow,true))prefs=menu.Nudge(z,prefs,-1);
                            if(ImGui.IsKeyPressed(ImGuiKey.RightArrow,true))prefs=menu.Nudge(z,prefs,1);
                        }
                    }
                    else if(hit)
                    {
                        if(z==Zone.Minimize)folded=true;
                        else prefs=menu.Click(z,prefs);
                        break;
                    }
                }
                if(menu.Gearsets.Open)
                {
                    if(edit)GearsetButtons(origin,scale);
                    else ReadGearsets();
                }
                Accept(before,prefs,dragging);
                if(menu.Closed)ClosePanel();
                prefs=Presentation();
                menu.Advance(io.DeltaTime,prefs,over);
                surface.Render(controls,origin,scale,menu,prefs,Activity(),focus);
                ShareButton(origin,scale,prefs);
                if(menu.Gearsets.Open)
                {
                    var field=GearsetPage.Field;
                    ImGui.SetCursorScreenPos(origin+new Vector2(field.X,field.Y)*scale);
                    GearsetInput(menu.Gearsets,field.W*scale,field.H*scale);
                }
                if(alert!=null && alert==issue)IssueBar(alert,origin,scale);
                if(!reportedSurface)
                {
                    reportedSurface=true;
                    log.Information($"Kinesis settings ready. Library={!menu.InKit}, scale={scale:F2}, kit={bank.Kit.Id}.");
                }
            }
            finally{ImGui.End();}
        }
        finally{ImGui.PopStyleVar(4);}
    }

}
