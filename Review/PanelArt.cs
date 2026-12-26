namespace Kinesis;

internal static class Sheet
{
    // The poster and the card share the same logo-free artwork.
    internal const int W=1930,H=1840;
    internal static readonly Slab Courier=new(965,1158,960,548),CourierSign=new(1264,0,448,196),
        CourierCard=new(1264,202,161,PanelModel.CardHeight),CourierBadge=new(1428,202,PanelModel.CardWidth,PanelModel.CardHeight),
        CourierDrive=new(1264,372,454,134),CourierIdle=new(1264,511,454,252),
        CourierKnob=new(1264,770,18,22),CourierSwitch=new(1286,770,62,32),
        CourierMark=new(1354,770,42,40),CourierWipe=new(1722,0,46,544),
        CourierMail=new(1404,770,58,44);
    internal static readonly Slab Thumbnail=new(968,764,120,PanelModel.CardHeight);
    internal static readonly Slab Home=new(0,0,960,548),Paper=new(0,550,960,548),Header=new(0,1100,1260,52);
    internal static readonly Slab Shelf=new(960,0,300,548),Chosen=new(960,550,PanelModel.CardWidth,PanelModel.CardHeight),Reset=new(964,722,32,32),Cm=new(998,722,28,26);
    internal static readonly Slab Sign=new(0,1155,448,196),Drive=new(0,1702,454,134),Idle=new(454,1246,454,252);
    internal static readonly Slab PickHint=new(455,1156,320,38),PauseHint=new(455,1199,320,38);
    internal static readonly Slab Wipe=new(912,1154,46,544);
    internal static readonly Slab Cross=new(296,1354,48,48);
    internal static readonly Slab Power=new(266,1408,43,44);
    internal static readonly Slab MasterOn=new(0,1408,131,44),MasterOff=new(133,1408,131,44);
    internal static readonly Slab SwitchOn=new(0,1454,62,32),SwitchOff=new(64,1454,62,32),
        Thumb=new(128,1454,27,32),Knob=new(157,1454,18,22),
        Minus=new(177,1454,32,32),Plus=new(212,1454,32,32);
    internal static readonly Slab Light=new(346,1354,42,42),
        Upper=new(390,1354,42,42),
        SuffixSec=new(373,1454,26,32),SuffixPct=new(401,1454,26,32);
    internal static readonly Slab Live=new(0,1501,454,52);
    internal static readonly Slab Mark=new(855,1501,42,40);
    internal static Slab Number(int n)=>new(456+n*17,1502+54,16,32);
    internal static Slab Symbol(int n)=>new(1264+(n%30)*20,834+(n/30)*24,20,24);
    internal const string Legend="0123456789·，、/!?第轮已暂停现等待登录战斗拔刀施法或表演中非地面步态请先停用旧版动作控制器切图集体过场重新识别本机角色使用原生站姿跳跃复合转向保持游戏采样次检查日志抬爪起势身行疾跑冲刺慢收减速落滞空轻重张望罐头开普通换键折返大角度变直回退音频道具暂不可用当前部骨骼匹配保原横其他，留情无支持与未就绪目标移动进入套装选择设置停止开关返回适失效形故障和接管面正在加载立打律启命令被占兼容骨架不符合出洁尔佩塔飞乘法杖离地起放松闭目待机回眸加载失败切换套装";
    internal static readonly string Symbols=new string(Legend.Distinct().ToArray());
}

// These commands are shared by the in-game integration and the desktop test renderer.
// Headings are rendered in the atlas so their weight is independent of the player's HUD font.
internal interface IPageCanvas
{
    void Image(Slab src,Slab dst,float opacity,uint tint);
    void Fill(Slab dst,uint rgb,float opacity);
}

internal sealed class PanelArt
{
    private const uint White=0xFFFFFF,Dark=0x1B1D20,Gold=0xFFD32E;
    internal static readonly Slab GilbertaTile=Portrait(1,Sheet.CourierCard);
    private bool courier;
    private uint Accent=>courier?0xF75440:Gold;
    private readonly IPageCanvas output;
    private float edge,offset;
    private float fade;
    internal PanelArt(IPageCanvas output)=>this.output=output;
    internal static readonly Slab TileArt=Portrait(0,Sheet.Thumbnail);
    private static Slab Portrait(int row,Slab image)
    {
        var b=PanelModel.Banner(row);
        return new(b.Right-image.W,b.Y,image.W,b.H);
    }
    private static float Range(float n)=>Math.Clamp(n,0,1);
    private static float Ease(float v){v=Range(v);return v*v*(3-2*v);}
    private static float Curve(float t,float start,float end)=>Ease((t-start)/(end-start));
    private void Blit(Slab src,float x,float y,float alpha=1,uint tint=White)=>
        Picture(src,new(x,y,src.W,src.H),alpha,tint);
    private void Picture(Slab src,Slab dst,float alpha=1,uint tint=White)
    {
        if(fade*alpha<.002f || dst.X>=edge || dst.Right<=0 || dst.H<=0 || dst.W<=0)return;
        if(dst.X<0 || dst.Right>edge || dst.Y<0 || dst.Bottom>PanelModel.H)
        {
            var x=Math.Max(0,dst.X);var right=Math.Min(edge,dst.Right);
            var y=Math.Max(0,dst.Y);var bottom=Math.Min(PanelModel.H,dst.Bottom);
            if(x>=right||y>=bottom)return;
            float sx=src.W/dst.W,sy=src.H/dst.H;
            src=new(src.X+(x-dst.X)*sx,src.Y+(y-dst.Y)*sy,(right-x)*sx,(bottom-y)*sy);
            dst=new(x,y,right-x,bottom-y);
        }
        output.Image(src,dst.Shift(offset,0),Range(fade*alpha),tint);
    }
    private void Fill(float x,float y,float w,float h,uint rgb,float a=1)
    {
        float left=Math.Max(x,0),right=Math.Min(edge,x+w);
        float top=Math.Max(y,0),bottom=Math.Min(PanelModel.H,y+h);
        if(a*fade<.002f||right<=left||bottom<=top)return;
        output.Fill(new(offset+left,top,right-left,bottom-top),rgb,Range(a*fade));
    }
    internal void Paint(PanelModel m,PanelPrefs p,NowPlaying now)
    {
        offset=0;edge=PanelModel.W;fade=1;
        float t=m.Reveal;
        float light=Curve(t,0,.325f);
        courier=p.Gilberta;
        float k=courier?0:light,g=courier?light:0;
        var first=PanelModel.Bounds(Zone.Pick);
        var second=PanelModel.Bounds(Zone.PickGilberta);
        Fill(first.X,first.Y,first.W,first.H,White);
        Fill(second.X,second.Y,second.W,second.H,White);
        Picture(Sheet.Thumbnail,TileArt,k);
        Picture(Sheet.CourierCard,GilbertaTile,g);
        Blit(Sheet.Shelf,0,52);
        Blit(Sheet.Chosen,first.X,first.Y,k);
        Blit(Sheet.CourierBadge,second.X,second.Y,g);
        Card(Zone.Pick,k);Card(Zone.PickGilberta,g);
        void Card(Zone which,float lit)
        {
            var bounds=PanelModel.Bounds(which);
            float h=Ease(m.Hover(which))*(1-lit);
            Fill(bounds.X,bounds.Y,bounds.W,3,White,.68f*h);
            Fill(bounds.X,bounds.Y,4,bounds.H,White,h);
        }
        if(p.Loading)
        {
            float flight=(m.Clock*1.5f)%1;
            Fill(16,504,268,2,Dark,.18f);
            Fill(16+202*Ease(flight),504,66,2,Dark);
        }
        var power=PanelModel.Bounds(Zone.Master);
        float over=Ease(m.Hover(Zone.Master));
        float y=power.Y-over;
        Blit(Sheet.MasterOff,power.X,y);
        Blit(Sheet.MasterOn,power.X,y,m.Master);
        Blit(Sheet.Power,power.X,y,m.Master);
        Blit(Sheet.Power,power.X,y,m.Master*light,Accent);
        Fill(power.X+8,y+40,111,2,p.Enabled?(light>.5f?Accent:White):Dark,over);
        offset=PanelModel.Rail;edge=960;
        if(t<1)
        {
            Blit(Sheet.Home,0,52);
            // The choice survives a pause. Neither the poster nor its badge is shown at rest.
            if(!p.ShowTheme)
            {
                if(p.Loading || now.Status=="套装加载失败")Type(now.Status,430,503,White);
                else Blit(p.Enabled?Sheet.PickHint:Sheet.PauseHint,320,484);
            }
        }
        if(t>.285f)Detail(m,p,now);
        offset=0;edge=PanelModel.W;fade=1;
        Blit(Sheet.Header,0,0);
        Blit(courier?Sheet.CourierMark:Sheet.Mark,18,6,light);
        Fill(1195,0,65,52,0xF05B31,.83f*m.Hover(Zone.Close));
        Blit(Sheet.Cross,1203,2);
    }
    private void Detail(PanelModel m,PanelPrefs p,NowPlaying now)
    {
        float t=Range((m.Reveal-.285f)/.715f);
        float enter=Curve(t,0,.77f);
        float cut=enter*1080-60;
        edge=Math.Min(960,cut);
        Fill(0,52,960,548,courier?0xF0E7DFu:0xFFDB60u);
        Blit(courier?Sheet.Courier:Sheet.Paper,0,52);
        float sign=Curve(t,.25f,.89f);
        float bounce=6*MathF.Sin(Curve(t,.61f,1)*MathF.PI);
        Blit(courier?Sheet.CourierSign:Sheet.Sign,-55*(1-sign)+bounce,417+13*(1-sign)-bounce*.5f,sign);
        float glint=Ease(.5f+.5f*MathF.Sin(m.Clock*2.618f));
        if(courier)
        {
            float fly=(m.Clock/4)%1;
            float show=Curve(fly,0,.18f)*(1-Curve(fly,.76f,1));
            Blit(Sheet.CourierMail,308+91*fly,445-72*fly-8*glint,show*sign);
            Star(48,231,15+11*glint,sign*.94f,false);
            Star(384,304,12+15*(1-glint),sign*.88f,false);
        }
        else
        {
            Star(80,419,30+14*glint,sign*(.56f+.44f*glint),false);
            Star(400,238,23+9*(1-glint),sign*(.90f-.33f*glint),false);
            Star(41,363,17+10*(1-glint),sign*(.82f-.21f*glint),true);
        }
        float drive=Curve(t,.37f,.85f);
        float idle=Curve(t,.46f,.94f);
        fade=drive;
        float dx=27*(1-drive);
        Blit(courier?Sheet.CourierDrive:Sheet.Drive,470+dx,125);
        Switch(m,Zone.Drive,dx,163,m.Drive);
        Height(m,dx,p);
        Fill(470+dx,125,454,134,0xF7F4EB,.44f*(1-m.Master));
        fade=idle;
        dx=29*(1-idle);
        Blit(courier?Sheet.CourierIdle:Sheet.Idle,470+dx,271);
        Switch(m,Zone.Idle,dx,315,m.Idle);
        Adjust(m,dx,415,p.Delay,true,p);
        Adjust(m,dx,490,p.Volume,false,p);
        Fill(470+dx,356,454,courier?73:157,0xFFFDF8,.50f*(1-m.Idle)*m.Master);
        Fill(470+dx,271,454,252,0xF7F4EB,.44f*(1-m.Master));
        float live=Curve(t,.52f,1);
        fade=live;
        float dy=(1-live)*16;
        Blit(Sheet.Live,470,536+dy);
        bool active=now.Ready && p.Enabled;
        for(int i=0;i<5;i++)
        {
            float height=active?6+(i==2?15:10)*(.5f+.5f*MathF.Sin(m.Clock*6.283f+i*1.4f)):3;
            Fill(491+i*4.6f,562+dy-height/2,2.65f,height,active?Accent:0xA0A199);
        }
        Status(now,p,532,562+dy,White);
        if(active && now.Cycle>0)Fill(470,585+dy,Math.Clamp(now.Phase,0,1)*439,3,Accent);
        if(cut>-50 && cut<1010)
        {
            edge=960;fade=1;
            Picture(courier?Sheet.CourierWipe:Sheet.Wipe,new(cut-50,52,100,548));
        }
        fade=1;
    }
    private void Star(float x,float y,float size,float a,bool yellow) =>
        Picture(yellow?Sheet.Upper:Sheet.Light,new(x-size*.5f,y-size*.5f,size,size),a);
    private void Switch(PanelModel m,Zone z,float dx,float y,float value)
    {
        float h=m.Hover(z);
        Fill(470+dx,y-44,4,83,Accent,h);
        Fill(481+dx,y-39,425,76,Accent,h*.08f);
        float x=838+dx;
        Blit(Sheet.SwitchOff,x,y-16);
        Blit(courier?Sheet.CourierSwitch:Sheet.SwitchOn,x,y-16,value);
        Blit(Sheet.Thumb,x+4+26*Ease(value),y-16,1,value>.45f?Accent:White);
    }
    private void Height(PanelModel m,float dx,PanelPrefs p)
    {
        float height=p.Height;
        float center=707.5f+dx;
        float head=center+height*(62.5f/PanelModel.MaxHeight);
        float h=m.Hover(Zone.HeightTrack);
        Blit(Sheet.Minus,607+dx,212,height<=-PanelModel.MaxHeight?.44f:1,m.Hover(Zone.HeightDown)>.4f?Accent:White);
        Blit(Sheet.Plus,776+dx,212,height>=PanelModel.MaxHeight?.44f:1,m.Hover(Zone.HeightUp)>.4f?Accent:White);
        Fill(MathF.Min(center,head),226,MathF.Abs(head-center),4,Dark);
        Picture(courier?Sheet.CourierKnob:Sheet.Knob,new(head-8-h,218-2*h,16+2*h,20+4*h));
        int tenths=(int)MathF.Round(Math.Abs(height*10));
        float end=862+dx;
        void Digit(int index,float x) => Picture(Sheet.Number(index),new(x,215,13,26));
        Digit(tenths%10,end-13);end-=10.5f;
        Digit(10,end-10);end-=5.2f;
        tenths/=10;
        do
        {
            Digit(tenths%10,end-13);
            tenths/=10;end-=10.5f;
        }while(tenths>0);
        if(height!=0)
        {
            Fill(end-10,227.5f,7,1.65f,Dark);
            if(height>0)Fill(end-7.3f,225,1.6f,7,Dark);
        }
        Blit(Sheet.Cm,859+dx,216);
        Fill(885+dx,212,32,32,Accent,m.Hover(Zone.HeightZero)*.67f);
        Blit(Sheet.Reset,885+dx,212,height==0?.42f:1);
    }
    private void Adjust(PanelModel m,float dx,float y,float value,bool delay,PanelPrefs p)
    {
        float a=Range(delay?(value-1f)/14f:value/100f);
        float at=PanelModel.TrackMin+dx+(PanelModel.TrackMax-PanelModel.TrackMin)*a;
        var less=delay?Zone.DelayDown:Zone.VolumeDown;
        var plus=delay?Zone.DelayUp:Zone.VolumeUp;
        var track=delay?Zone.DelayTrack:Zone.VolumeTrack;
        float h=m.Hover(track);
        Blit(Sheet.Minus,492+dx,y-16,!p.Enabled||!p.Idle&&(delay||!p.Gilberta)||m.Can(less,p)||m.Busy?1:.44f,m.Hover(less)>.4f?Accent:White);
        Blit(Sheet.Plus,870+dx,y-16,!p.Enabled||!p.Idle&&(delay||!p.Gilberta)||m.Can(plus,p)||m.Busy?1:.44f,m.Hover(plus)>.4f?Accent:White);
        Fill(546+dx,y-2.5f,302*a,5,Dark);
        for(int i=1;i<10 && i<a*10;i++)Fill(546+dx+i*30.2f-.5f,y-2.5f,1,5,White,.72f);
        Picture(courier?Sheet.CourierKnob:Sheet.Knob,new(at-9-h,y-11-2*h,18+2*h,22+4*h));
        Blit(delay?Sheet.SuffixSec:Sheet.SuffixPct,875+dx,y-51);
        int q=(int)MathF.Round(delay?value*10:value);
        float end=877+dx;
        if(delay)
        {
            Blit(Sheet.Number(q%10),end-16,y-51);end-=12.8f;
            Blit(Sheet.Number(10),end-13,y-51);end-=6.4f;
            q/=10;
        }
        do
        {
            Blit(Sheet.Number(q%10),end-16,y-51);
            q/=10;end-=13;
        }while(q>0);
    }
    private float Type(ReadOnlySpan<char> str,float x,float middle,uint rgb)
    {
        foreach(char c in str)
        {
            if(c==' '){x+=6;continue;}
            int index=Sheet.Symbols.IndexOf(c);
            if(index<0)index=Sheet.Symbols.IndexOf('?');
            int w=char.IsAsciiDigit(c)?10:c=='·'?9:16;
            Blit(Sheet.Symbol(index),x+(w-20)*.5f,middle-12,1,rgb);
            x+=w;
        }
        return x;
    }
    private void Status(NowPlaying live,PanelPrefs p,float x,float y,uint rgb)
    {
        string? issue=!p.Enabled?"已暂停":!p.Idle && !p.Gilberta?null:live.AudioMissing?"演出音频暂不可用":
            live.LayerMissing?"演出道具暂不可用":live.FaceMissing?"面部不匹配，保留游戏表情":null;
        if(issue!=null){Type(issue,x,y,rgb);return;}
        x=Type(live.Status,x,y,rgb);
        if(live.Cycle<=0)return;
        x=Type("  ·  第 ",x,y,rgb);
        Span<char> n=stackalloc char[12];
        if(live.Cycle.TryFormat(n,out int count))x=Type(n[..count],x,y,rgb);
        Type(" 轮",x,y,rgb);
    }
}
