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
    private bool loadingKit;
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
    private int frames;
    private float scale;
    private void Frame()
    {
        ImGui.NewFrame();
        var viewport=ImGui.GetMainViewport();
        scale=PanelModel.WindowScale(ImGui.GetFontSize(),viewport.WorkSize.X,viewport.WorkSize.Y);
        if(panel)ThemedPanel(new ImTextureID((nint)92));
        ImGui.Render();
        var data=ImGui.GetDrawData();
        frames++;
        if(panel && frames>1)
            Check(data.CmdListsCount>0 && data.TotalVtxCount>=12,"empty geometry");
    }
    private void Point(float x,float y)
    {
        var p=menuAt+new Vector2(x,y)*scale;
        ImGui.GetIO().AddMousePosEvent(p.X,p.Y);Frame();
    }
    private void Hold(bool down){ImGui.GetIO().AddMouseButtonEvent(0,down);Frame();}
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
        config=JsonSerializer.Deserialize<Configuration>("""{"Kit":"sweetpie","Volume":50,"IdleSeconds":2.0,"Version":1}""",Host.Options)!;
        config.Normalize();
        Check(config.Kit=="kelubi" && !config.KitChosen && config.Volume==50 && config.IdleSeconds==2,"legacy defaults");
        Open();Frame();Frame();Frame();
        Check(menuAt.X>=0 && menuAt.Y>=0 && menuAt.X+scale*PanelModel.W<=w && menuAt.Y+scale*PanelModel.H<=h,"fit");
        // Real pointer coordinates detect stale hotspots independently of the rectangles under test.
        void Tap(float x,float y){Point(x,y);Hold(true);Hold(false);Frame();}
        Tap(218,562);Check(!config.Enabled && !config.KitChosen && pi.Writes==1,"master on library");
        Click(Zone.Pick);Check(!config.KitChosen && !config.Enabled && !menu.InKit && pi.Writes==1,"pick while paused");
        Tap(218,562);Check(config.Enabled && !menu.InKit && pi.Writes==2,"master before first pick");
        Click(Zone.Pick);Check(config.KitChosen && menu.Busy && pi.Writes==3,"first pick");
        Tap(218,562);Check(!config.Enabled && !menu.InKit && pi.Writes==4,"pause during wipe");
        Tap(218,562);Check(config.Enabled && menu.Busy && pi.Writes==5,"resume during wipe");
        WaitForTheme();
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
        int beforeTeaser=pi.Writes;
        Tap(175,402);Tap(36,475);Tap(271,388);Tap(139,260);Tap(143,380);
        Check(!loadingKit && config.Kit=="kelubi" && config.Enabled && pi.Writes==beforeTeaser,"teaser and gutters are inert");
        Tap(175,321);Check(loadingKit && requested=="gilberta" && config.Kit=="kelubi","start deferred selection");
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
        Point(266,25);Hold(true);Point(290,40);Hold(false);
        Check(menuAt.X+scale*PanelModel.W<=w+1 && menuAt.Y+scale*PanelModel.H<=h+1,"window out of bounds");
        io.AddKeyEvent(ImGuiKey.Escape,true);Frame();io.AddKeyEvent(ImGuiKey.Escape,false);Frame();
        Check(!panel,"escape");
        Check(loadingFor==0,"close pending");
        Console.WriteLine($"OK ImGui {w}x{h}, font {fontScale:F2}, scale {scale:F3}, {frames} frames, {pi.Writes} saves.");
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
