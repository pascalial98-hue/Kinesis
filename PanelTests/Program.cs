using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;

namespace Kinesis;

// Standalone ImGui context. Only the preferences host, data source and log
// are doubles. Input below is local to this process. No client is used.
public sealed unsafe partial class Plugin
{
    private sealed class Host
    {
        internal string Last="";
        internal int Writes;
        internal MotionKit Kit=>Catalog.First;
        internal static readonly JsonSerializerOptions Options=new(){IncludeFields=true};
        internal void SavePluginConfig(Configuration c){ Last=JsonSerializer.Serialize(c,Options); Writes++; }
        internal void Information(string s)=>Console.WriteLine(s);
    }
    private bool panel=true;
    private readonly Host pi=new(),log=new(),bank=new();
    private Configuration config=new();
    private int CurrentGearset=8;
    private bool HasGearsetOwner=true;
    private readonly List<GearsetRule> GearRules=new();
    private string? BoundKit(int number)=>GearsetRules.KitFor(GearRules,number);
    private uint RulesVersion;
    private int RuleConflict(int editing,string text)=>GearsetRules.Conflict(GearRules,editing,text);
    private bool SaveRule(int editing,string text,string kit)
    {
        Check(HasGearsetOwner && GearsetRules.Save(GearRules,editing,text,kit),"invalid save");
        RulesVersion++;return true;
    }
    private bool DeleteRule(int editing)
    {
        Check(HasGearsetOwner && GearsetRules.Delete(GearRules,editing),"invalid deletion");
        RulesVersion++;return true;
    }
    private bool loadingKit;
    private bool failed;
    private KitIssue? issue;
    private string? copied;
    private int copyCount;
    private bool clipboardUnavailable;
    private void WriteReport(string text)
    {
        if(clipboardUnavailable)throw new InvalidOperationException("Clipboard busy");
        copied=text;copyCount++;
    }
    private string? requested;
    private void ChooseKit(string id){requested=id;loadingKit=true;}
    private void FinishKit()
    {
        Check(loadingKit && requested!=null,"Missing kit request");
        config.Kit=requested!;config.KitChosen=true;requested=null;loadingKit=false;Save();
    }
    private NowPlaying Activity()=>new("抬爪待机",2,.35f,true);
    private void Save(){if(!config.Enabled){requested=null;loadingKit=false;}config.Normalize();pi.SavePluginConfig(config);}
    private void Open(){menu.Open(Presentation());panel=true;}
    private static void Check(bool ok,string why)
    {
        if(!ok)throw new InvalidDataException(why);
    }
    private int frames,peakVertices;
    private float scale;
    private void Frame()
    {
        ImGui.NewFrame();
        var viewport=ImGui.GetMainViewport();
        scale=PanelModel.WindowScale(ImGui.GetFontSize(),viewport.WorkSize.X,viewport.WorkSize.Y,issue!=null);
        if(panel)ThemedPanel(new ImTextureID((nint)92));
        ImGui.Render();
        var data=ImGui.GetDrawData();
        frames++;
        if(panel && frames>1)
        {
            Check(data.CmdListsCount>0 && data.TotalVtxCount>=(fold>0?4:12),"empty geometry");
            peakVertices=Math.Max(peakVertices,data.TotalVtxCount);
        }
    }
    private void MoveTo(Vector2 p){ImGui.GetIO().AddMousePosEvent(p.X,p.Y);Frame();}
    private void Point(float x,float y)=>MoveTo(menuAt+new Vector2(x,y)*scale);
    private void Hold(bool down){ImGui.GetIO().AddMouseButtonEvent(0,down);Frame();}
    private void DragPointer(Vector2 from,Vector2 to)
    {
        MoveTo(from);Hold(true);MoveTo(to);Frame();Hold(false);Frame();
    }
    private void CenterHeader()
    {
        Point(400,25);Hold(true);Hold(false);Hold(true);Hold(false);Frame();
    }
    private void CheckEdges(Vector2 center)
    {
        var vp=ImGui.GetMainViewport();
        var min=vp.Pos;var max=min+vp.Size;
        var room=max-new Vector2(PanelModel.W,PanelModel.H)*scale;
        var grab=new Vector2(340,32)*scale;var back=new Vector2(540,32)*scale;
        void Edge(Vector2 boundary,Vector2 delta)
        {
            DragPointer(menuAt+grab,boundary+delta*scale+grab);
            Check(Vector2.Dot(menuAt-boundary,delta)>0,"edge was clamped "+delta);
            var data=ImGui.GetDrawData();
            for(int i=0;i<data.CmdListsCount;i++)
            {
                var cmds=data.CmdLists[i]->CmdBuffer;
                for(int j=0;j<cmds.Size;j++)
                {
                    var clip=cmds.Data[j].ClipRect;
                    Check(clip.X>=min.X && clip.Y>=min.Y && clip.Z<=max.X && clip.W<=max.Y,"unclipped panel");
                }
            }
            DragPointer(menuAt+back,center+back);
            Check(Vector2.Distance(menuAt,center)<=2,"could not grab clipped header "+delta);
        }
        Edge(new(min.X,center.Y),new(-180,0));Edge(new(room.X,center.Y),new(180,0));
        Edge(new(center.X,min.Y),new(0,-12));Edge(new(center.X,room.Y),new(0,110));
        DragPointer(menuAt+grab,center+grab+new Vector2(-60,18)*scale);
        Check(Vector2.Distance(menuAt,center)>10,"title drag ignored");
        CenterHeader();Check(Vector2.Distance(menuAt,center)<=2,"double click to center");
    }
    private void AwaitFold(bool compact)
    {
        double until=ImGui.GetTime()+1;
        bool tween=false;
        while(fold!=(compact?1:0) && ImGui.GetTime()<until)
        {
            Frame();
            if(fold is <=0 or >=1)continue;
            var data=ImGui.GetDrawData();
            float lo=float.MaxValue,hi=float.MinValue;
            for(int i=0;i<data.CmdListsCount;i++)
            {
                var v=data.CmdLists[i]->VtxBuffer;
                for(int j=0;j<v.Size;j++){float x=v.Data[j].Pos.X;lo=Math.Min(lo,x);hi=Math.Max(hi,x);}
            }
            tween|=hi-lo>90*scale && hi-lo<(PanelModel.W-40)*scale;
        }
        Check(folded==compact && fold==(compact?1:0) && tween,"missing rendered fold transition "+compact);
        Frame();
    }
    private void Click(Zone z)
    {
        var a=PanelModel.Bounds(z);
        Point(a.X+a.W*.5f,a.Y+a.H*.5f);Hold(true);Hold(false);Frame();
    }
    private void WaitForTheme()
    {
        for(int i=0;i<48;i++)Frame();
        Check(menu.InKit && menu.Reveal==1 && !menu.Busy,"theme not ready");
    }
    private void Run(float w,float h,float fontScale)
    {
        var io=ImGui.GetIO();
        io.IniFilename=null;
        io.DisplaySize=new Vector2(w,h);io.DeltaTime=1/60f;io.FontGlobalScale=fontScale;
        io.Fonts.AddFontDefault();
        Check(io.Fonts.Build(),"font atlas");
        io.Fonts.SetTexID(0,new ImTextureID((nint)1));
        foreach(var phase in Enum.GetValues<PackStep>())
        {
            ImGui.NewFrame();
            PackPanel.Draw(new(phase,62),null,"",phase!=PackStep.Unpack);
            ImGui.Render();
            Check(ImGui.GetDrawData().TotalVtxCount>36,"missing asset progress");
        }
        ImGui.NewFrame();
        PackPanel.Draw(default,new("K07","动作资源准备失败","请检查磁盘空间。","test"),"复制诊断信息",true);
        ImGui.Render();
        Check(ImGui.GetDrawData().TotalVtxCount>36,"missing repair controls");
        config=JsonSerializer.Deserialize<Configuration>("""{"Kit":"sweetpie","Volume":50,"IdleSeconds":2.0,"Version":1}""",Host.Options)!;
        config.Normalize();
        Check(config.Kit=="kelubi" && !config.KitChosen && config.Volume==50 && config.IdleSeconds==2,"legacy defaults");
        Open();Frame();Frame();Frame();
        Check(menuAt.X>=0 && menuAt.Y>=0 && menuAt.X+scale*PanelModel.W<=w && menuAt.Y+scale*PanelModel.H<=h,"fit");
        // Real pointer coordinates detect stale hotspots independently of the rectangles under test.
        void Tap(float x,float y){Point(x,y);Hold(true);Hold(false);Frame();}
        var origin=menuAt;
        var page=menu.Gearsets;
        void Entry(string digits)
        {
            Tap(900,172);
            if(digits.Length==0){io.AddKeyEvent(ImGuiKey.Backspace,true);Frame();io.AddKeyEvent(ImGuiKey.Backspace,false);}
            else foreach(char c in digits)io.AddInputCharacter(c);
            Frame();Frame();
            Check(page.Entry==digits,"manual entry "+digits+" actual "+page.Entry);
        }
        Tap(841,25);Check(page.Open && page.Equipped==8 && menuAt==origin,"gearset tab");
        Entry("1,3,8-12");
        Point(325,580);Point(1210,75);Point(940,168);
        for(int i=0;i<30;i++)Frame();
        Check(page.Entry=="1,3,8-12" && page.Open && menuAt==origin,"pointer motion disturbed rule entry");
        Tap(907,255);
        Check(RulesVersion==0 && !config.KitChosen,"edits must be explicit");
        Tap(1110,477);
        Check(BoundKit(1)==Catalog.DefaultId && BoundKit(9)==Catalog.DefaultId && GearRules.Count==1,"save group");
        Tap(662,95);Tap(907,363);
        foreach(var text in new[]{"0","101","1000","12x","3-1","1,3",""})
        {
            Entry(text);Tap(1110,477);
            Check(RulesVersion==1 && page.Conflict==(text=="1,3"?1:-1),"invalid/conflict "+text);
        }
        Entry("100");Tap(1110,477);
        Check(BoundKit(100)==Catalog.ZhuangId && GearRules.Count==2,"last number");
        Tap(443,153);Tap(907,309);Tap(1110,477);
        Check(BoundKit(8)==Catalog.GilbertaId && GearRules.Count==2,"reassign group");
        Tap(907,478);Check(BoundKit(8)!=null && page.Confirm,"confirm delete");Tap(907,478);
        Check(BoundKit(8)==null && GearRules.Count==1,"delete");
        Tap(1130,167);Check(page.Entry=="8","append current");
        for(int n=1;n<=6;n++)SaveRule(-1,n.ToString(),Catalog.DefaultId);
        Frame();Check(page.Entry=="" && page.Editing<0,"stale draft");
        Tap(700,533);Tap(454,154);Check(page.Editing==6,"last page");
        Tap(375,531);Check(page.Start==0,"previous page");
        HasGearsetOwner=false;CurrentGearset=0;GearRules.Clear();RulesVersion++;Frame();
        Tap(907,255);Check(page.Editing<0 && page.Equipped==0 && !page.Can(GearsetPage.Save),"logged out");
        HasGearsetOwner=true;RulesVersion++;
        io.AddKeyEvent(ImGuiKey.Escape,true);Frame();io.AddKeyEvent(ImGuiKey.Escape,false);Frame();
        Check(panel && !menu.Gearsets.Open && pi.Writes==0,"return to settings");
        Tap(218,562);Check(!config.Enabled && !config.KitChosen && pi.Writes==1,"master on library");
        Click(Zone.Gearsets);Check(page.Entry=="","unknown gearset fallback");
        Entry("1");Tap(900,360);Tap(1110,477);Tap(1148,94);
        Check(BoundKit(1)==Catalog.ZhuangId && !config.Enabled && !menu.Gearsets.Open && !config.KitChosen && !loadingKit,"binding while paused");
        CurrentGearset=8;
        Click(Zone.Pick);Check(!config.KitChosen && !config.Enabled && !menu.InKit && pi.Writes==1,"pick while paused");
        Tap(218,562);Check(config.Enabled && !menu.InKit && pi.Writes==2,"master before first pick");
        Click(Zone.Pick);Check(config.KitChosen && menu.Busy && pi.Writes==3,"first pick");
        Tap(218,562);Check(!config.Enabled && !menu.InKit && pi.Writes==4,"pause during wipe");
        Tap(218,562);Check(config.Enabled && menu.Busy && pi.Writes==5,"resume during wipe");
        WaitForTheme();
        var still=Presentation();
        // Move across the portrait, control pane, then off-window. No hover
        // motion may drag the window, select an action or dirty preferences.
        for(int i=0;i<90;i++)Point(312+i*10,326+193*MathF.Sin(i*.09f));
        Check(menu.ParallaxX>.5f,"pointer was not mapped to the scaled panel");
        Point(-8,-8);
        for(int i=0;i<60;i++)Frame();
        Check(Math.Abs(menu.ParallaxX)<.01f && Math.Abs(menu.ParallaxY)<.01f,"focus exit did not recenter");
        Check(menuAt==origin && still==Presentation() && pi.Writes==5 && !menu.Busy,"pointer drift");
        Click(Zone.Gearsets);
        Check(!menu.Can(Zone.Idle,Presentation()) && !menu.Can(Zone.HeightTrack,Presentation()),"hidden buttons active");
        Tap(1007,228);Check(config.HeightCm==0 && !loadingKit,"hidden height changed");
        Click(Zone.Gearsets);Check(!menu.Gearsets.Open && menu.InKit,"return to active kit");
        Tap(1158,90);Check(config.Enabled && pi.Writes==5,"stale master in detail header");
        Click(Zone.HeightUp);Check(config.HeightCm==.1f,"height increment "+config.HeightCm);
        Click(Zone.HeightZero);Check(config.HeightCm==0,"height reset");
        Click(Zone.HeightDown);Check(config.HeightCm==-.1f,"height decrement");
        int writes=pi.Writes;
        Point(1007,228);Hold(true);
        Point(1099,228);Check(config.HeightCm==10 && pi.Writes==writes,"drag preview");
        Point(890,228);Check(config.HeightCm==-10 && pi.Writes==writes,"negative limit");
        Hold(false);Check(pi.Writes==writes+1,"drag release");
        Click(Zone.HeightZero);
        Click(Zone.Idle);Check(!config.Idle,"idle");
        Click(Zone.VolumeDown);Check(config.Volume==50,"disabled volume");
        Click(Zone.HeightDown);Check(config.HeightCm==-.1f,"height independent from idle");
        Click(Zone.Idle);Click(Zone.VolumeDown);Click(Zone.DelayUp);
        Check(config.Idle && config.Volume==49 && config.IdleSeconds==2.1f,"live preferences");
        Click(Zone.Drive);Check(!config.InertialTravel,"drive");
        Click(Zone.Master);Click(Zone.HeightUp);Check(config.HeightCm==-.1f && !config.Enabled,"disabled controls");
        Click(Zone.Close);Check(!panel,"close while paused");
        config=JsonSerializer.Deserialize<Configuration>(pi.Last,Host.Options)!;config.Normalize();Open();Frame();Frame();
        Check(!menu.InKit && menu.Reveal==0 && !config.Enabled && config.KitChosen && config.HeightCm==-.1f,"reopen while paused");
        Tap(218,562);WaitForTheme();
        Check(config.Enabled && config.KitChosen && config.HeightCm==-.1f,"restore remembered kit");
        config.Enabled=false; // Equivalent to the command path with the window still open.
        for(int i=0;i<36;i++)Frame();
        Check(!menu.InKit && menu.Reveal==0 && config.KitChosen,"external pause");
        config.Enabled=true;WaitForTheme();
        Click(Zone.Close);Check(!panel,"close");
        config=JsonSerializer.Deserialize<Configuration>(pi.Last,Host.Options)!;config.Normalize();Open();Frame();Frame();
        Check(menu.InKit && menu.Reveal==1 && !menu.Busy && config.HeightCm==-.1f &&
              config.Volume==49 && config.IdleSeconds==2.1f && config.Kit=="kelubi" && config.Enabled,"reopen");
        int beforeThird=pi.Writes;
        Tap(139,228);Tap(143,320);Tap(271,413);Tap(271,504);Tap(1100,89);
        Check(!loadingKit && config.Kit=="kelubi" && config.Enabled && pi.Writes==beforeThird,"library margins or inactive switch");
        Tap(175,367);
        Check(loadingKit && requested==Catalog.ZhuangId && config.Kit=="kelubi","deferred third kit");
        FinishKit();WaitForTheme();
        Check(config.ThunderEnabled && config.HeightCm==0 && Presentation().Zhuang && !menu.Can(Zone.PickZhuang,Presentation()),"third active kit");
        Tap(1160,90);Check(!config.ThunderEnabled && config.Idle,"independent thunder toggle");
        Click(Zone.HeightDown);Click(Zone.HeightDown);Click(Zone.HeightDown);
        Click(Zone.Idle);Click(Zone.VolumeUp);Check(config.Volume==49,"muted audio unavailable");
        Click(Zone.KitOption);Click(Zone.VolumeUp);Check(config.Volume==50 && !config.Idle,"dash-only audio");
        Click(Zone.VolumeDown);Click(Zone.Idle);Click(Zone.KitOption);
        Click(Zone.Close);
        config=JsonSerializer.Deserialize<Configuration>(pi.Last,Host.Options)!;config.Normalize();Open();Frame();Frame();
        Check(Presentation().Zhuang && !config.ThunderEnabled && config.HeightCm==-.3f && menu.Reveal==1,"remember selected third kit");
        Click(Zone.Master);for(int i=0;i<39;i++)Frame();
        Check(menu.Reveal==0 && !menu.Can(Zone.KitOption,Presentation()),"third kit did not pause");
        Click(Zone.Master);WaitForTheme();Click(Zone.Pick);FinishKit();WaitForTheme();
        Check(config.HeightCm==-.1f && !menu.Can(Zone.KitOption,Presentation()) && config.KitHeightsCm[Catalog.ZhuangId]==-.3f,"third kit persistence");
        Tap(175,274);Check(loadingKit && requested=="gilberta" && config.Kit=="kelubi","start deferred selection");
        Click(Zone.HeightUp);Check(config.HeightCm==-.1f,"changed controls before commit");
        Click(Zone.Master);Check(!config.Enabled && !loadingKit && config.Kit=="kelubi","cancel pending kit");
        Click(Zone.Master);WaitForTheme();
        Click(Zone.PickGilberta);FinishKit();Frame();
        Check(menu.Busy && config.HeightCm==0,"wipe/height on first Gilberta selection");
        WaitForTheme();
        Check(menu.Can(Zone.Pick,Presentation()) && !menu.Can(Zone.PickGilberta,Presentation()),"second active kit");
        Click(Zone.HeightUp);Click(Zone.HeightUp);Click(Zone.Idle);Click(Zone.VolumeUp);Click(Zone.DelayUp);
        Check(!config.Idle && config.HeightCm==.2f && config.Volume==50 && config.IdleSeconds==2.1f,
            "flight gain and disabled delay");
        Click(Zone.Close);
        config=JsonSerializer.Deserialize<Configuration>(pi.Last,Host.Options)!;config.Normalize();Open();Frame();Frame();
        Check(menu.Reveal==1 && Presentation().Gilberta && config.HeightCm==.2f,"forgot active second kit");
        Click(Zone.Master);for(int i=0;i<38;i++)Frame();Check(!menu.InKit && !menu.Busy && menu.Reveal==0 && !config.Enabled && Presentation().Gilberta,
            "neutral after second kit");
        Click(Zone.Master);WaitForTheme();Click(Zone.Pick);FinishKit();WaitForTheme();
        Check(config.HeightCm==-.1f && config.Kit=="kelubi" && config.KitHeightsCm["gilberta"]==.2f,"independent trim");
        Tap(169,461);Check(loadingKit && requested==Catalog.RossiId && config.Kit=="kelubi","fourth pick");
        FinishKit();WaitForTheme();
        Check(Presentation().Rossi && config.SkipEnabled && !menu.Can(Zone.PickRossi,Presentation()),"fourth kit active");
        Tap(1160,90);Check(!config.SkipEnabled && !config.ThunderEnabled,"skip toggle coupled");
        Click(Zone.HeightUp);
        Click(Zone.Close);
        config=JsonSerializer.Deserialize<Configuration>(pi.Last,Host.Options)!;config.Normalize();Open();Frame();Frame();
        Check(Presentation().Rossi && !config.SkipEnabled && config.HeightCm==.1f && menu.Reveal==1,"fourth persistence");
        Click(Zone.KitOption);Check(config.SkipEnabled && !config.ThunderEnabled,"independent skip setting");
        Click(Zone.Gearsets);Entry("44");Tap(903,410);
        Check(page.Target==Catalog.RossiId && menu.Gearsets.Open,"fourth gearset button");
        Tap(1102,477);Check(BoundKit(44)==Catalog.RossiId,"fourth gearset save");
        Click(Zone.PickZhuang);FinishKit();WaitForTheme();
        Check(!page.Open && Presentation().Zhuang && !config.ThunderEnabled && config.HeightCm==-.3f,"state isolation");
        Click(Zone.Pick);FinishKit();WaitForTheme();
        Check(config.HeightCm==-.1f && config.KitHeightsCm[Catalog.RossiId]==.1f,"fourth height isolation");
        Check(!config.ShareIdle03,"no implicit LL sharing");
        Check(ShareTooltip.Contains("Lightless待机动作同步（实验）") && ShareTooltip.Contains("本机待机动作衔接") &&
              ShareTooltip.Contains("从第二轮起，双方都没有待机特效和音效") && ShareTooltip.Contains("14 种体型") &&
              ShareTooltip.Contains("高地之民男性 01–04") && !ShareTooltip.Contains("仅猫魅族"),"idle sync notice");
        Tap(525,26);Check(config.ShareIdle03 && !menu.Gearsets.Open,"Lightless title toggles sync");
        Tap(648,26);Check(!config.ShareIdle03 && menuAt==origin,"experimental badge toggles without moving");
        Tap(680,26);Check(config.ShareIdle03 && !menu.Gearsets.Open && JsonSerializer.Deserialize<Configuration>(pi.Last,Host.Options)!.ShareIdle03,"LL toggle persistence");
        Tap(680,26);Check(!config.ShareIdle03 && !menu.Gearsets.Open && config.Kit=="kelubi","LL toggle isolated");
        still=Presentation();writes=pi.Writes;
        CheckEdges(origin);
        Click(Zone.Gearsets);Entry("24,37-40");Tap(907,309);
        var revision=RulesVersion;
        DragPointer(menuAt+new Vector2(570,25)*scale,menuAt+new Vector2(510,43)*scale);
        Check(!config.ShareIdle03 && Vector2.Distance(menuAt,origin)>10,"dragging sync control must move panel only");
        var restored=menuAt;
        Click(Zone.Minimize);AwaitFold(true);
        var offset=new Vector2(20)*scale;
        var destination=restored+new Vector2(175,321)*scale; // Over a kit card.
        DragPointer(iconAt+offset,destination);
        Check(folded && fold==1 && Vector2.Distance(iconAt+offset,destination)<=3,"icon drag opened or missed");
        MoveTo(iconAt+offset);Hold(true);Hold(false);AwaitFold(false);
        Check(panel && Vector2.Distance(menuAt,restored)<=2 && Vector2.Distance(menuAt,origin)>10,"lost expanded position");
        Check(page.Open && page.Entry=="24,37-40" && page.Target==Catalog.GilbertaId && RulesVersion==revision,"lost or saved draft");
        Check(still==Presentation() && !loadingKit && pi.Writes==writes && copyCount==0,"window action triggered a control");
        Click(Zone.Gearsets);
        // A fresh diagnostic must remain available after docking the icon at a
        // corner, resizing the viewport and restoring the full settings window.
        var parked=iconAt;
        Click(Zone.Minimize);AwaitFold(true);
        Check(iconAt==parked,"forgot parked icon");
        DragPointer(iconAt+offset,io.DisplaySize-Vector2.One);
        var corner=iconAt;
        failed=true;
        issue=KitIssue.Create("K01",new InvalidDataException(@"C:\Users\PrivateName\secret.log",new IOException("Player ID 12345678")),
            new Version(15,0),Catalog.First,Catalog.Gilberta,false,true,211,"Running","pose",Node.Story,Gait.Run);
        Frame();Frame();
        Check(iconAt==corner && fold==1,"diagnostic moved the icon");
        io.DisplaySize=new Vector2(800,480);Frame();Frame();
        Check(iconAt.X>=0 && iconAt.Y>=0 && iconAt.X<=760 && iconAt.Y<=440,"icon stranded after resize");
        io.DisplaySize=new Vector2(w,h);Frame();Frame();
        MoveTo(iconAt+offset);Hold(true);Hold(false);AwaitFold(false);
        Check(menuAt.Y+scale*(PanelModel.H+PanelModel.AlertHeight)<=h+1,"diagnostic bar clipped");
        Check(copyCount==0 && copied==null,"copied before user action");
        Click(Zone.PickZhuang);Check(!loadingKit,"request during failed update");
        clipboardUnavailable=true;
        Tap(1126,640);Check(copyCount==0 && CopyLabel(issue).Contains("失败"),"clipboard busy");
        clipboardUnavailable=false;Tap(1126,640);
        Check(copied==issue.Report && copyCount==1 && CopyLabel(issue).Contains("已复制"),"copy button");
        Check(copied!.Contains("InvalidDataException") && copied.Contains("IOException") &&
            !copied.Contains("PrivateName") && !copied.Contains("12345678"),"unexpected copied data");
        Click(Zone.Gearsets);Frame();
        issue=KitIssue.Create("K05",null,null,Catalog.First,Catalog.Zhuang,true,false,15000,"RanToCompletion","switch",Node.Story,Gait.Run);
        Check(CopyLabel(issue)=="复制诊断信息","stale confirmation");
        Tap(1126,640);Check(copyCount==2 && copied==issue.Report,"copy in gearset page");
        Click(Zone.Gearsets);issue=null;failed=false;Frame();Frame();
        io.AddKeyEvent(ImGuiKey.Escape,true);Frame();io.AddKeyEvent(ImGuiKey.Escape,false);Frame();
        Check(!panel,"escape");
        Check(loadingFor==0,"close pending");
        Check(peakVertices<=4096,"panel vertex budget exceeded: "+peakVertices);
        Console.WriteLine($"OK ImGui {w}x{h}, font {fontScale:F2}, scale {scale:F3}, {frames} frames, {pi.Writes} saves, peak {peakVertices} vertices. Edges, folding, drag, resize, diagnostics.");
    }
    public static void Main()
    {
        LayoutChecks.Run();
        foreach(var size in new[]{(1280,720,1f),(1920,1080,1.35f),(3440,1440,2f),(1024,600,2f)})
        {
            var context=ImGui.CreateContext();
            try{new Plugin().Run(size.Item1,size.Item2,size.Item3);}
            finally{ImGui.DestroyContext(context);}
        }
    }
}
