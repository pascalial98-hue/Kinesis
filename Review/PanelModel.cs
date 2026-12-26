namespace Kinesis;

// The active theme follows the host's committed selection. Loading can be cancelled with master power.
internal readonly record struct Slab(float X,float Y,float W,float H)
{
    internal float Right=>X+W;
    internal float Bottom=>Y+H;
    internal bool Has(float x,float y)=>x>=X && y>=Y && x<Right && y<Bottom;
    internal Slab Shift(float dx,float dy)=>new(X+dx,Y+dy,W,H);
}

internal readonly record struct PanelPrefs(bool Chosen,bool Enabled,bool Inertia,bool Idle,float Delay,int Volume,float Height=0,bool Gilberta=false,bool Loading=false)
{
    // Pausing hides the theme without discarding the last explicit selection.
    internal bool ShowTheme=>Enabled && Chosen;
}
internal readonly record struct NowPlaying(string Status,int Cycle,float Phase,bool Ready, bool AudioMissing=false,
    bool LayerMissing=false,bool FaceMissing=false);
internal enum Zone
{
    None,Close,Pick,Master,Drive,HeightDown,HeightTrack,HeightUp,HeightZero,Idle,DelayDown,DelayTrack,DelayUp,VolumeDown,VolumeTrack,VolumeUp,PickGilberta,Count
}

internal sealed class PanelModel
{
    internal const int Rail=300,W=1260,H=600,Top=52;
    internal const float MaxHeight=HeightTrim.LimitCm;
    internal const float TrackMin=546,TrackMax=848;
    internal const float Duration=.64f;
    // The last banner is baked into the shelf and has no Zone or playable kit.
    internal const int CardWidth=268,CardHeight=108,CardPitch=119;
    internal static Slab Banner(int index)=>new(16,148+index*CardPitch,CardWidth,CardHeight);
    private static readonly Slab[] Areas=[
        default,new(1195,0,65,52),Banner(0),
        new(153,540,131,44),new(770,125,454,73),
        new(902,207,40,42),new(942,207,132,42),new(1074,207,38,42),new(1184,207,36,42),
        new(770,271,454,83),
        new(787,396,42,38),new(829,396,336,38),new(1165,396,42,38),
        new(787,471,42,38),new(829,471,336,38),new(1165,471,42,38),Banner(1)];
    private readonly float[] over=new float[(int)Zone.Count];
    private bool inside,gilberta;
    internal bool Closed {get;private set;}
    internal float Reveal {get;private set;}
    internal float Clock {get;private set;}
    internal float Master {get;private set;}
    internal float Drive {get;private set;}
    internal float Idle {get;private set;}
    internal float Hover(Zone z)=>over[(int)z];
    internal bool InKit=>inside;
    internal bool Busy=>Reveal!=(inside?1:0);
    internal static Slab Bounds(Zone id)=>Areas[(int)id];
    internal static float WindowScale(float font,float width,float height)
    {
        float desired=Math.Clamp(float.IsFinite(font)?font/17f:1f,.80f,2f);
        return Math.Min(desired,Math.Max(.05f,Math.Min((width-18)/W,(height-18)/H)));
    }
    internal void Open(PanelPrefs prefs)
    {
        inside=prefs.ShowTheme;gilberta=prefs.Gilberta;Reveal=inside?1:0;
        Closed=false;Clock=0;Array.Clear(over);
        Master=prefs.Enabled?1:0;Drive=prefs.Inertia?1:0;Idle=prefs.Idle?1:0;
    }
    internal void Escape()=>Closed=true;
    internal bool Can(Zone z,PanelPrefs p)
    {
        if(Closed || z<=Zone.None || z>=Zone.Count)return false;
        // The system switch lives on the persistent rail, even during a theme change.
        if(z is Zone.Close or Zone.Master)return true;
        if(!p.Enabled || p.Loading || Busy || inside!=p.ShowTheme || gilberta!=p.Gilberta)return false;
        if(z==Zone.Pick)return !inside || p.Gilberta;
        if(z==Zone.PickGilberta)return !inside || !p.Gilberta;
        if(!inside)return false;
        if(z==Zone.Idle || z==Zone.Drive)return true;
        if(z==Zone.HeightDown)return p.Height>-MaxHeight;
        if(z==Zone.HeightUp)return p.Height<MaxHeight;
        if(z==Zone.HeightZero)return p.Height!=0;
        if(z==Zone.HeightTrack)return true;
        if(!p.Idle && !(p.Gilberta && z is Zone.VolumeDown or Zone.VolumeTrack or Zone.VolumeUp))return false;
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
            case Zone.Pick:
            case Zone.PickGilberta:
                inside=true;return p with {Chosen=true,Gilberta=z==Zone.PickGilberta};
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
        float Step(float v,bool state,float speed)=>Math.Clamp(v+(state?1:-1)*dt*speed,0,1);
        // Command changes (/kinesis on|off) and clicks share this reversible transition.
        if(gilberta!=p.Gilberta)
        {
            gilberta=p.Gilberta;
            // Switch via the neutral plate so the incoming text and portrait
            // can never be mixed with the previous kit's controls.
            Reveal=0;Array.Clear(over);
        }
        inside=p.ShowTheme;
        Reveal=Step(Reveal,inside,inside?1/Duration:1/.42f);
        Master=Step(Master,p.Enabled,8);Drive=Step(Drive,p.Inertia,8);Idle=Step(Idle,p.Idle,8);
        for(int i=1;i<over.Length;i++)over[i]=Step(over[i],i==(int)hover&&Can(hover,p),9);
    }
}
