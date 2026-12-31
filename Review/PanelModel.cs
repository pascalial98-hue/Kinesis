namespace Kinesis;

// The active theme follows the host's committed selection. Loading can be cancelled with master power.
internal readonly record struct Slab(float X,float Y,float W,float H)
{
    internal float Right=>X+W;
    internal float Bottom=>Y+H;
    internal bool Has(float x,float y)=>x>=X && y>=Y && x<Right && y<Bottom;
    internal Slab Shift(float dx,float dy)=>new(X+dx,Y+dy,W,H);
}

internal enum PanelTheme { Kelubi, Gilberta, Zhuang, Rossi }
internal readonly record struct PanelPrefs(bool Chosen,bool Enabled,bool Inertia,bool Idle,float Delay,int Volume,float Height=0,PanelTheme Theme=PanelTheme.Kelubi,bool Loading=false,bool ThunderEnabled=true,bool SkipEnabled=true)
{
    internal bool Gilberta=>Theme==PanelTheme.Gilberta;
    internal bool Zhuang=>Theme==PanelTheme.Zhuang;
    internal bool Rossi=>Theme==PanelTheme.Rossi;
    internal bool OptionEnabled=>Rossi?SkipEnabled:ThunderEnabled;
    internal bool TravelAudio=>Gilberta || Zhuang && ThunderEnabled;
    // Pausing hides the theme without discarding the last explicit selection.
    internal bool ShowTheme=>Enabled && Chosen;
}
internal readonly record struct NowPlaying(string Status,int Cycle,float Phase,bool Ready, bool AudioMissing=false,
    bool LayerMissing=false,bool FaceMissing=false);
internal enum Zone
{
    None,Close,Pick,Master,Drive,HeightDown,HeightTrack,HeightUp,HeightZero,Idle,DelayDown,DelayTrack,DelayUp,VolumeDown,VolumeTrack,VolumeUp,PickGilberta,PickZhuang,PickRossi,KitOption,Gearsets,Minimize,Count
}

// The gearset editor occupies the detail pane. Its hit targets are disjoint
// from each other and replace, rather than overlay, the animation controls.
internal sealed class GearsetPage
{
    internal const int Slots=100,CurrentButton=1,Back=2,Clear=3,Save=4,Add=5,Prev=6,Next=7,
        FirstRow=8,Rows=6,FirstKit=FirstRow+Rows;
    internal static int Last=>FirstKit+Catalog.Kits.Count-1;
    internal static readonly string[] Numbers=Enumerable.Range(0,Slots+1).Select(i=>i.ToString("D2",System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    internal bool Open,Owner,Confirm,Loaded;
    internal bool Preview {get;set;}
    internal int Equipped,Hot,Editing=-1,Start,Conflict=-1,Revision;
    internal uint Version {get;set;}
    internal string Entry="",Target="";
    internal IReadOnlyList<GearsetRule> Rules=[];
    internal static readonly Slab Field=new(810,151,262,39);
    internal string Feedback=>!Owner?"角色未就绪":Conflict>0?"编号 "+Conflict+" 已在其他规则中":
        Conflict<0 && Entry.Length>0?"请输入 1 至 100 的编号":"例  1,3,8-12";
    internal void Edit(int index)
    {
        Revision++;
        Editing=index;
        Confirm=false;
        Entry=index<0?"":Rules[index].Text;
        Target=index<0?"":Rules[index].Kit;
        if(index>=0)Start=index/Rows*Rows;
    }
    internal void Toggle()
    {
        Open=!Open;Hot=0;Loaded=false;
        Edit(-1);
    }
    internal static Slab Bounds(int id)=>id switch
    {
        CurrentButton=>new(1086,151,138,39),
        Back=>new(1096,73,128,38),
        Clear=>new(810,453,176,43),
        Save=>new(998,453,226,43),
        Add=>new(602,73,135,38),
        Prev=>new(332,515,95,38),
        Next=>new(642,515,95,38),
        <FirstKit=>new(332,128+(id-FirstRow)*63,405,55),
        _=>new(810,228+(id-FirstKit)*54,414,47)
    };
    internal bool Can(int id)=>id switch
    {
        Back=>true,
        CurrentButton=>Owner && Equipped>0,
        Clear=>Owner && Editing>=0,
        Save=>Owner && Target.Length>0 && Conflict==0,
        Add=>Owner,
        Prev=>Start>0,
        Next=>Start+Rows<Rules.Count,
        <FirstKit=>Owner && Start+id-FirstRow<Rules.Count,
        _=>Owner && Target!=Catalog.Kits[id-FirstKit].Id
    };
}

internal sealed class PanelModel
{
    internal readonly GearsetPage Gearsets=new();
    internal const int Rail=300,W=1260,H=600,Top=52;
    internal const float MaxHeight=HeightTrim.LimitCm;
    internal const float TrackMin=546,TrackMax=848;
    internal const float Duration=.64f;
    internal const int CardWidth=268,CardHeight=82,CardPitch=93;
    internal static Slab Banner(int index)=>new(16,140+index*CardPitch,CardWidth,CardHeight);
    private static readonly Slab[] Areas=[
        default,new(1195,0,65,52),Banner(0),
        new(153,540,131,44),new(770,125,454,73),
        new(902,207,40,42),new(942,207,132,42),new(1074,207,38,42),new(1184,207,36,42),
        new(770,271,454,83),
        new(787,396,42,38),new(829,396,336,38),new(1165,396,42,38),
        new(787,471,42,38),new(829,471,336,38),new(1165,471,42,38),Banner(1),Banner(2),Banner(3),new(969,65,255,49),
        new(790,6,195,40),new(1138,0,55,52)];
    private readonly float[] over=new float[(int)Zone.Count];
    private bool inside;
    private PanelTheme theme;
    internal float KitOption {get;private set;}
    internal bool Closed {get;private set;}
    internal float Reveal {get;private set;}
    internal float Clock {get;private set;}
    private float aimX,aimY;
    internal float ParallaxX {get;private set;}
    internal float ParallaxY {get;private set;}
    // Window-local design units. Invalid mouse positions also occur during focus changes.
    internal void Aim(float x,float y)
    {
        if(!(x>=0 && x<W && y>=0 && y<H)){RestPointer();return;}
        aimX=x*(2f/W)-1;
        aimY=y*(2f/H)-1;
    }
    internal void RestPointer()=>aimX=aimY=0;
    internal float Master {get;private set;}
    internal float Drive {get;private set;}
    internal float Idle {get;private set;}
    internal float Hover(Zone z)=>over[(int)z];
    internal bool InKit=>inside;
    internal bool Busy=>Reveal!=(inside?1:0);
    internal static Slab Bounds(Zone id)=>Areas[(int)id];
    internal const int AlertHeight=80;
    internal static float WindowScale(float font,float width,float height,bool alert=false)
    {
        float desired=Math.Clamp(float.IsFinite(font)?font/17f:1f,.80f,2f);
        return Math.Min(desired,Math.Max(.05f,Math.Min((width-18)/W,(height-18)/(H+(alert?AlertHeight:0)))));
    }
    internal void Open(PanelPrefs prefs)
    {
        Gearsets.Open=false;
        inside=prefs.ShowTheme;theme=prefs.Theme;KitOption=prefs.OptionEnabled?1:0;Reveal=inside?1:0;
        Closed=false;Clock=0;Array.Clear(over);
        RestPointer();ParallaxX=ParallaxY=0;
        Master=prefs.Enabled?1:0;Drive=prefs.Inertia?1:0;Idle=prefs.Idle?1:0;
    }
    internal void Escape()
    {
        if(Gearsets.Open)Gearsets.Toggle();
        else Closed=true;
    }
    internal bool Can(Zone z,PanelPrefs p)
    {
        if(Closed || z<=Zone.None || z>=Zone.Count)return false;
        // The system switch lives on the persistent rail, even during a theme change.
        if(z is Zone.Close or Zone.Master or Zone.Gearsets or Zone.Minimize)return true;
        if(Gearsets.Open)return p.Enabled && !p.Loading && !Busy && z is Zone.Pick or Zone.PickGilberta or Zone.PickZhuang or Zone.PickRossi;
        if(!p.Enabled || p.Loading || Busy || inside!=p.ShowTheme || theme!=p.Theme)return false;
        if(z==Zone.Pick)return !inside || p.Theme!=PanelTheme.Kelubi;
        if(z==Zone.PickRossi)return !inside || !p.Rossi;
        if(z==Zone.PickZhuang)return !inside || !p.Zhuang;
        if(z==Zone.PickGilberta)return !inside || !p.Gilberta;
        if(!inside)return false;
        if(z==Zone.Idle || z==Zone.Drive)return true;
        if(z==Zone.KitOption)return p.Zhuang || p.Rossi;
        if(z==Zone.HeightDown)return p.Height>-MaxHeight;
        if(z==Zone.HeightUp)return p.Height<MaxHeight;
        if(z==Zone.HeightZero)return p.Height!=0;
        if(z==Zone.HeightTrack)return true;
        if(!p.Idle && !(p.TravelAudio && z is Zone.VolumeDown or Zone.VolumeTrack or Zone.VolumeUp))return false;
        return z switch
        {
            Zone.DelayDown=>p.Delay>1,Zone.DelayUp=>p.Delay<15,
            Zone.VolumeDown=>p.Volume>0,Zone.VolumeUp=>p.Volume<100,_=>true
        };
    }
    internal PanelPrefs Click(Zone z,PanelPrefs p)
    {
        if(!Can(z,p))return p;
        switch(z)
        {
            case Zone.Gearsets:Gearsets.Toggle();return p;
            case Zone.Pick:
            case Zone.PickGilberta:
            case Zone.PickZhuang:
            case Zone.PickRossi:
                Gearsets.Open=false;
                inside=true;
                var pick=z switch
                {
                    Zone.PickGilberta=>PanelTheme.Gilberta,
                    Zone.PickZhuang=>PanelTheme.Zhuang,
                    Zone.PickRossi=>PanelTheme.Rossi,
                    _=>PanelTheme.Kelubi
                };
                return p with {Chosen=true,Theme=pick};
            case Zone.KitOption:return p.Rossi?p with {SkipEnabled=!p.SkipEnabled}:p with {ThunderEnabled=!p.ThunderEnabled};
            case Zone.Close:Closed=true;return p;
            case Zone.Master:
                var next=p with {Enabled=!p.Enabled};
                inside=next.ShowTheme;
                return next;
            case Zone.Idle:return p with {Idle=!p.Idle};
            case Zone.Drive:return p with {Inertia=!p.Inertia};
            case Zone.HeightZero:return p with {Height=0};
            case Zone.HeightDown:case Zone.HeightUp:return Nudge(Zone.HeightTrack,p,z==Zone.HeightDown?-1:1);
            case Zone.DelayDown:case Zone.DelayUp:return Nudge(Zone.DelayTrack,p,z==Zone.DelayDown?-1:1);
            case Zone.VolumeDown:case Zone.VolumeUp:return Nudge(Zone.VolumeTrack,p,z==Zone.VolumeDown?-1:1);
            default:return p;
        }
    }
    internal PanelPrefs Nudge(Zone z,PanelPrefs p,int direction)
    {
        if(!Can(z,p))return p;
        return z switch
        {
            Zone.HeightTrack=>p with {Height=Math.Clamp(MathF.Round(p.Height*10)+Math.Sign(direction),-MaxHeight*10,MaxHeight*10)/10f},
            Zone.DelayTrack=>p with {Delay=Math.Clamp(MathF.Round(p.Delay*10)+Math.Sign(direction),10,150)/10f},
            Zone.VolumeTrack=>p with {Volume=Math.Clamp(p.Volume+Math.Sign(direction),0,100)},
            _=>p
        };
    }
    internal PanelPrefs Drag(Zone z,PanelPrefs p,float x)
    {
        if(!Can(z,p)||!float.IsFinite(x))return p;
        if(z==Zone.HeightTrack)return p with {Height=MathF.Round(Math.Clamp((x-Rail-707.5f)/62.5f,-1,1)*MaxHeight*10)/10f};
        float a=Math.Clamp((x-Rail-TrackMin)/(TrackMax-TrackMin),0,1);
        return z switch
        {
            Zone.DelayTrack=>p with {Delay=MathF.Round(10+140*a)/10f},
            Zone.VolumeTrack=>p with {Volume=(int)MathF.Round(100*a)},_=>p
        };
    }
    internal void Advance(float dt,PanelPrefs p,Zone hover)
    {
        dt=float.IsFinite(dt)?Math.Clamp(dt,0,.1f):0;
        Clock=(Clock+dt)%48;
        if(Gearsets.Open || !p.ShowTheme)RestPointer();
        float follow=1-MathF.Exp(-dt*5.5f);
        ParallaxX+=(aimX-ParallaxX)*follow;
        ParallaxY+=(aimY-ParallaxY)*follow;
        float Step(float v,bool state,float speed)=>Math.Clamp(v+(state?1:-1)*dt*speed,0,1);
        // Command changes (/kinesis on|off) and clicks share this reversible transition.
        if(theme!=p.Theme)
        {
            theme=p.Theme;
            // Switch via the neutral plate so the incoming text and portrait
            // can never be mixed with the previous kit's controls.
            Reveal=0;Array.Clear(over);
        }
        inside=p.ShowTheme;
        Reveal=Step(Reveal,inside,inside?1/Duration:1/.42f);
        KitOption=Step(KitOption,p.OptionEnabled,8);
        Master=Step(Master,p.Enabled,8);Drive=Step(Drive,p.Inertia,8);Idle=Step(Idle,p.Idle,8);
        for(int i=1;i<over.Length;i++)over[i]=Step(over[i],i==(int)hover&&Can(hover,p),9);
    }
}
