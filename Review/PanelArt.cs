namespace Kinesis;

internal static class Sheet
{
    // The poster and the card share the same logo-free artwork.
    internal const int W=1930,H=3370;
    internal static readonly Slab RedHero=new(2,2818,494,548),RedPlate=new(500,2818,960,548),
        RedDrive=new(1464,2818,454,134),RedIdle=new(1464,2956,454,252),RedSign=new(1464,3212,448,154),
        RedCard=new(1264,288,136,PanelModel.CardHeight),RedBadge=new(1404,288,PanelModel.CardWidth,PanelModel.CardHeight),
        RedKnob=new(890,2101,18,22),RedSwitch=new(890,2127,62,32),
        RedMark=new(890,2164,42,40),RedWipe=new(1826,0,46,544),RedFlare=new(890,2209,44,44);
    internal static readonly Slab KelubiHero=new(2,2264,494,548),CourierHero=new(500,2264,494,548),
        JadeHero=new(998,2264,494,548),JadeBack=new(1496,2264,430,548),Dots=new(474,1602,422,180);
    internal static readonly Slab Jade=new(965,1710,960,548),JadeSign=new(0,1981,448,196),
        JadeCard=new(458,2101,116,PanelModel.CardHeight),JadeBadge=new(614,2101,PanelModel.CardWidth,PanelModel.CardHeight),
        JadeDrive=new(0,1843,454,134),JadeIdle=new(458,1843,454,252),
        JadeKnob=new(0,2182,18,22),JadeSwitch=new(23,2182,62,32),
        JadeMark=new(89,2182,42,40),JadeWipe=new(1774,0,46,544),JadeSpark=new(137,2182,44,44);
    internal static readonly Slab Courier=new(965,1158,960,548),CourierSign=new(1264,0,448,196),
        CourierCard=new(1264,202,123,PanelModel.CardHeight),CourierBadge=new(1428,202,PanelModel.CardWidth,PanelModel.CardHeight),
        CourierDrive=new(1264,372,454,134),CourierIdle=new(1264,511,454,252),
        CourierKnob=new(1264,770,18,22),CourierSwitch=new(1286,770,62,32),
        CourierMark=new(1354,770,42,40),CourierWipe=new(1722,0,46,544),
        CourierMail=new(1404,770,58,44);
    internal static readonly Slab Thumbnail=new(968,764,134,PanelModel.CardHeight);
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
    internal const string Legend="0123456789·，、/!?第轮已暂停现等待登录战斗拔刀施法或表演中非地面步态请先停用旧版动作控制器切图集体过场重新识别本机角色使用原生站姿跳跃复合转向保持游戏采样次检查日志抬爪起势身行疾跑冲刺慢收减速落滞空轻重张望罐头开普通换键折返大角度变直回退音频道具暂不可用当前部骨骼匹配保原横其他，留情无支持与未就绪目标移动进入套装选择设置停止开关返回适失效形故障和接管面正在加载立打律启命令被占兼容骨架不符合出洁尔佩塔飞乘法杖离地起放松闭目待机回眸加载失败切换套装庄方宜化雷疾行天师仪投影抱小兽悬坐驻足回望";
    internal const string Links="装备联动编号绑定宏命令全局开关登录角色已暂停当前动作套装返回解除未使用选择右侧的更改跟随保持切换点击设置为此个小刻洁尔佩塔庄方宜仅本地对应时会自动保存请先暂无按数字指定选中启用后生效规则添加编辑删除确认输入至例在上一下页新建组条其他多+,.-/kinesit";
    internal static readonly string Symbols=new string((Legend+Links+"洛茜轻快跳步旋刀驻足环顾反应").Distinct().ToArray());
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
    internal static readonly Slab ZhuangTile=Portrait(2,Sheet.JadeCard);
    internal static readonly Slab RossiTile=Portrait(3,Sheet.RedCard);
    private bool courier,jade,rossi;
    private const uint Red=0xFF4855;
    private uint Accent=>rossi?Red:jade?0x55EAC1:courier?0xF75440:Gold;
    private Slab Knob=>rossi?Sheet.RedKnob:jade?Sheet.JadeKnob:courier?Sheet.CourierKnob:Sheet.Knob;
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
        courier=p.Gilberta;jade=p.Zhuang;rossi=p.Rossi;
        float k=courier || jade || rossi?0:light,g=courier?light:0,z=jade?light:0,r=rossi?light:0;
        var first=PanelModel.Bounds(Zone.Pick);
        var second=PanelModel.Bounds(Zone.PickGilberta);
        var third=PanelModel.Bounds(Zone.PickZhuang);
        var fourth=PanelModel.Bounds(Zone.PickRossi);
        Fill(fourth.X,fourth.Y,fourth.W,fourth.H,White);
        Fill(third.X,third.Y,third.W,third.H,White);
        Fill(first.X,first.Y,first.W,first.H,White);
        Fill(second.X,second.Y,second.W,second.H,White);
        Picture(Sheet.Thumbnail,TileArt,k);
        Picture(Sheet.CourierCard,GilbertaTile,g);
        Picture(Sheet.JadeCard,ZhuangTile,z);
        Picture(Sheet.RedCard,RossiTile,r);
        Blit(Sheet.Shelf,0,52);
        Blit(Sheet.Chosen,first.X,first.Y,k);
        Blit(Sheet.CourierBadge,second.X,second.Y,g);
        Blit(Sheet.JadeBadge,third.X,third.Y,z);
        Blit(Sheet.RedBadge,fourth.X,fourth.Y,r);
        Card(Zone.Pick,k);Card(Zone.PickGilberta,g);Card(Zone.PickZhuang,z);Card(Zone.PickRossi,r);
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
        if(t<1 && !m.Gearsets.Open)
        {
            Blit(Sheet.Home,0,52);
            Flow(m.Clock,false);
            // The choice survives a pause. Neither the poster nor its badge is shown at rest.
            if(!p.ShowTheme)
            {
                if(p.Loading || now.Status=="套装加载失败")Type(now.Status,430,503,White);
                else Blit(p.Enabled?Sheet.PickHint:Sheet.PauseHint,320,484);
            }
        }
        if(!m.Gearsets.Open && t>.285f)Detail(m,p,now);
        offset=0;edge=PanelModel.W;fade=1;
        if(m.Gearsets.Open)Gearsets(m.Gearsets,p);
        Blit(Sheet.Header,0,0);
        Blit(rossi?Sheet.RedMark:jade?Sheet.JadeMark:courier?Sheet.CourierMark:Sheet.Mark,18,6,light);
        var tab=PanelModel.Bounds(Zone.Gearsets);
        var page=m.Gearsets;
        uint mark=light>.5f?Accent:White;
        Fill(tab.X,tab.Y,tab.W,tab.H,White,page.Open?.16f:.07f+.09f*m.Hover(Zone.Gearsets));
        for(int i=0;i<4;i++)Fill(tab.X+16+i%2*9,18+i/2*9,7,7,mark);
        Type("装备联动",tab.X+48,26,White);
        Fill(tab.X+124,15,1,22,White,.18f);
        Type(page.Equipped>0?GearsetPage.Numbers[page.Equipped]:"设置",tab.X+144,26,mark);
        Fill(tab.X,tab.Bottom-2,tab.W,2,mark,page.Open?1:m.Hover(Zone.Gearsets));
        var minimize=PanelModel.Bounds(Zone.Minimize);
        float hot=m.Hover(Zone.Minimize);
        Fill(minimize.X,0,minimize.W,minimize.H,mark,.14f*hot);
        Fill(minimize.X+18,26,19,2.5f,White);
        Fill(minimize.X+18,26,19,2.5f,mark,hot);
        Fill(1195,0,65,52,0xF05B31,.83f*m.Hover(Zone.Close));
        Blit(Sheet.Cross,1203,2);
    }
    private void Gearsets(GearsetPage page,PanelPrefs p)
    {
        const uint grey=0x535A5D,muted=0x81888A;
        uint AccentFor(string? id)=>id switch { Catalog.DefaultId=>Gold,Catalog.GilbertaId=>0xFC6551,Catalog.ZhuangId=>0x55DFBF,Catalog.RossiId=>Red,_=>0xB4B9BC };
        uint accent=p.ShowTheme?Accent:White;
        void Button(int id,string label,bool solid=false)
        {
            var b=GearsetPage.Bounds(id);
            bool disabled=!page.Can(id),lit=!disabled && (solid || page.Hot==id);
            Fill(b.X,b.Y,b.W,b.H,lit?Dark:0xE1E4E4);
            Type(label,b.X+(b.W-TextWidth(label))*.5f,b.Y+b.H*.5f,disabled?muted:lit?White:Dark);
            if(page.Hot==id)Fill(b.X,b.Bottom-3,b.W,3,accent);
        }
        Fill(300,52,960,548,0xEFF1F1);
        Fill(770,52,490,548,0xFCFCF9);
        Fill(769,52,1,548,0xD2D7D8);
        Fill(332,71,25,4,Dark);
        Type("绑定规则",332,100,Dark,1.42f);
        Type("仅当前角色",452,102,grey);
        Button(GearsetPage.Add,"+ 添加规则",true);
        if(page.Rules.Count==0)
        {
            Fill(332,128,405,365,White,.58f);
            Type("暂无绑定规则",483,309,grey);
        }
        for(int i=0;i<GearsetPage.Rows && i+page.Start<page.Rules.Count;i++)
        {
            int index=page.Start+i,id=GearsetPage.FirstRow+i;
            var b=GearsetPage.Bounds(id);
            var rule=page.Rules[index];
            bool selected=index==page.Editing;
            uint stripe=AccentFor(rule.Kit);
            Fill(b.X,b.Y,b.W,b.H,selected?Dark:id==page.Hot?0xDCE1E0u:White);
            Fill(b.X,b.Y,5,b.H,stripe);
            Type(Catalog.Resolve(rule.Kit).Title,b.X+18,b.Y+28,selected?stripe:Dark,1.1f);
            var text=rule.Text;
            Type(text.Length>17?text[..15]+"...":text,b.X+118,b.Y+28,selected?White:grey);
            Type("编辑",b.Right-54,b.Y+28,selected?stripe:grey);
        }
        if(page.Rules.Count>GearsetPage.Rows)
        {
            Button(GearsetPage.Prev,"上一页");
            Button(GearsetPage.Next,"下一页");
            Type($"{page.Start/GearsetPage.Rows+1}  /  {(page.Rules.Count-1)/GearsetPage.Rows+1}",509,534,Dark);
        }
        Type(p.Enabled?"切换装备时自动切换动作套装":"已暂停，启用后生效",332,576,grey);
        Type(page.Editing<0?"添加规则":"编辑规则",810,95,Dark,1.42f);
        Button(GearsetPage.Back,"返回设置");
        Type("装备编号",810,129,Dark);
        var field=GearsetPage.Field;
        bool bad=page.Conflict!=0 && page.Entry.Length!=0;
        Fill(field.X-2,field.Y-2,field.W+4,field.H+4,bad?0xCC532Eu:0xA7ADAFu);
        if(page.Preview)
        {
            Fill(field.X,field.Y,field.W,field.H,0xF2F4F4);
            Type(page.Entry.Length>12?page.Entry[..10]+"...":page.Entry,field.X+10,170,Dark);
        }
        Button(GearsetPage.CurrentButton,page.Equipped>0?"+ 当前  "+GearsetPage.Numbers[page.Equipped]:"暂无当前装备");
        Type(page.Feedback,810,208,bad?0xB23318u:grey);
        for(int i=0;i<Catalog.Kits.Count;i++)
        {
            var entry=Catalog.Kits[i];
            int id=GearsetPage.FirstKit+i;
            var b=GearsetPage.Bounds(id);
            bool bound=page.Target==entry.Id,over=page.Hot==id;
            uint stripe=AccentFor(entry.Id);
            Fill(b.X,b.Y,b.W,b.H,bound?Dark:over?0xDCE1E0u:0xEFF1F1u);
            Fill(b.X,b.Y,5,b.H,stripe);
            Type(GearsetPage.Numbers[i+1],b.X+20,b.Y+b.H/2,bound?stripe:grey);
            Type(entry.Title,b.X+60,b.Y+b.H/2,bound?White:Dark,1.17f);
            if(bound || over)Type(bound?"已选中":"选择",b.X+195,b.Y+b.H/2,bound?stripe:Dark);
            var image=entry.Id switch{Catalog.GilbertaId=>Sheet.CourierCard,Catalog.ZhuangId=>Sheet.JadeCard,Catalog.RossiId=>Sheet.RedCard,_=>Sheet.Thumbnail};
            float width=image.W*b.H/image.H;
            Picture(image,new(b.Right-width,b.Y,width,b.H),bound || over?1:.74f);
            if(!page.Owner)Fill(b.X,b.Y,b.W,b.H,White,.52f);
        }
        Button(GearsetPage.Clear,page.Confirm?"确认删除":"删除规则");
        Button(GearsetPage.Save,"保存规则",true);
        Fill(810,510,414,70,Dark);
        Fill(810,510,5,70,accent);
        Type("宏命令",828,532,White);
        Type("/kinesis kit 1",906,532,White,1.1f);
        Type("1 小刻   2 洁尔佩塔   3 庄方宜   4 洛茜",828,558,0xD7DBDC);
    }
    // One tapered halftone field, baked into the shared sheet. Each pass fades
    // out before wrapping. Stay outside the text and the central portrait.
    private void Flow(float time,bool theme)
    {
        for(int i=0;i<2;i++)
        {
            float u=(time/12+i*.5f)%1, v=(time/16+.25f+i*.5f)%1;
            float a=MathF.Sin(MathF.PI*u),b=MathF.Sin(MathF.PI*v);
            if(theme)
            {
                uint ink=rossi?0xAB1931u:jade?0x137C74u:courier?0xAA3621u:0xF68309u;
                // Keep the title switch clear on kits with an extra option.
                if(jade || rossi)Picture(Sheet.Dots,new(650+265*u,533-176*u,342,165),a*a*.32f,ink);
                else Picture(Sheet.Dots,new(562+298*u,57-25*u,350,114),a*a*.29f,ink);
                Picture(Sheet.Dots,new(-330+342*v,419-104*v,368,165),b*b*.44f);
            }
            else
            {
                Picture(Sheet.Dots,new(-340+392*u,431-141*u,426,180),a*a*.23f);
                Picture(Sheet.Dots,new(530+372*v,198-125*v,426,180),b*b*.20f);
            }
        }
    }
    private void PortraitLayers(PanelModel m)
    {
        // Move the sampling window inside the art. Nothing moves across the
        // fixed frame, even at the furthest pointer position during a wipe.
        float phase=m.Clock*(MathF.Tau/48);
        float x=4.8f*m.ParallaxX+1.65f*MathF.Sin(phase*6);
        float y=3.2f*m.ParallaxY+2.1f*MathF.Sin(phase*8)+.45f*MathF.Sin(phase*11);
        if(jade)Layer(Sheet.JadeBack,-.52f*x,-.52f*y,4.8f);
        Layer(rossi?Sheet.RedHero:jade?Sheet.JadeHero:courier?Sheet.CourierHero:Sheet.KelubiHero,x,y,8.2f+MathF.Sin(phase*5));
        void Layer(Slab image,float dx,float dy,float margin)
        {
            const float w=494,h=548;
            float sx=image.W/w,sy=image.H/h,vertical=margin*h/w;
            Picture(new(image.X+(margin-dx)*sx,image.Y+(vertical-dy)*sy,
                (w-2*margin)*sx,(h-2*vertical)*sy),new(0,52,w,h));
        }
    }
    private void Detail(PanelModel m,PanelPrefs p,NowPlaying now)
    {
        float t=Range((m.Reveal-.285f)/.715f);
        float enter=Curve(t,0,.77f);
        float cut=enter*1080-60;
        edge=Math.Min(960,cut);
        Fill(0,52,960,548,rossi?0xEAE9ECu:jade?0xE6F2ECu:courier?0xF0E7DFu:0xFFDB60u);
        PortraitLayers(m);
        Blit(rossi?Sheet.RedPlate:jade?Sheet.Jade:courier?Sheet.Courier:Sheet.Paper,0,52);
        Flow(m.Clock,true);
        float sign=Curve(t,.25f,.89f);
        float bounce=6*MathF.Sin(Curve(t,.61f,1)*MathF.PI);
        Blit(rossi?Sheet.RedSign:jade?Sheet.JadeSign:courier?Sheet.CourierSign:Sheet.Sign,-55*(1-sign)+bounce,(rossi?438:417)+13*(1-sign)-bounce*.5f,sign);
        float glint=Ease(.5f+.5f*MathF.Sin(m.Clock*(MathF.Tau/2.4f)));
        float fx=-2.7f*m.ParallaxX+1.5f*MathF.Sin(m.Clock*(MathF.Tau/8));
        float fy=-2.1f*m.ParallaxY+1.8f*MathF.Sin(m.Clock*(MathF.Tau/4));
        if(rossi)
        {
            for(int i=0;i<5;i++)
            {
                float u=(m.Clock/4+i*.2f)%1;
                float x=(i%2==0?35:358)+54*u+8*MathF.Sin(MathF.Tau*u+i);
                float y=(i%2==0?404:430)-270*u;
                float size=14+5*glint+i*2;
                Picture(Sheet.RedFlare,new(x+fx,y+fy,size,size),sign*MathF.Sin(u*MathF.PI));
            }
        }
        else if(jade)
        {
            for(int i=0;i<3;i++)
            {
                float u=(m.Clock/3+i/3f)%1;
                float x=i==0?47+39*u:i==1?382+29*u:141-39*u;
                float y=(i==1?390:345)-137*u;
                float sz=11+9*glint+i*3;
                Picture(Sheet.JadeSpark,new(x+fx,y+fy,sz,sz),sign*MathF.Sin(u*MathF.PI));
            }
        }
        else if(courier)
        {
            float fly=(m.Clock/4)%1;
            float show=Curve(fly,0,.18f)*(1-Curve(fly,.76f,1));
            Blit(Sheet.CourierMail,308+91*fly+fx,445-72*fly-8*glint+fy,show*sign);
            Star(48+fx,231+fy,15+11*glint,sign*.94f,false);
            Star(384+fx*.65f,304+fy*.65f,12+15*(1-glint),sign*.88f,false);
        }
        else
        {
            Star(80+fx,419+fy,30+14*glint,sign*(.56f+.44f*glint),false);
            Star(400+fx*.65f,238+fy*.65f,23+9*(1-glint),sign*(.90f-.33f*glint),false);
            Star(41+fx*.4f,363+fy*.4f,17+10*(1-glint),sign*(.82f-.21f*glint),true);
        }
        float drive=Curve(t,.37f,.85f);
        float idle=Curve(t,.46f,.94f);
        fade=drive;
        float dx=27*(1-drive);
        if(jade || rossi)Switch(m,Zone.KitOption,0,89,m.KitOption);
        Blit(rossi?Sheet.RedDrive:jade?Sheet.JadeDrive:courier?Sheet.CourierDrive:Sheet.Drive,470+dx,125);
        Switch(m,Zone.Drive,dx,163,m.Drive);
        Height(m,dx,p);
        Fill(470+dx,125,454,134,0xF7F4EB,.44f*(1-m.Master));
        fade=idle;
        dx=29*(1-idle);
        Blit(rossi?Sheet.RedIdle:jade?Sheet.JadeIdle:courier?Sheet.CourierIdle:Sheet.Idle,470+dx,271);
        Switch(m,Zone.Idle,dx,315,m.Idle);
        Adjust(m,dx,415,p.Delay,true,p);
        Adjust(m,dx,490,p.Volume,false,p);
        Fill(470+dx,356,454,p.TravelAudio?73:157,0xFFFDF8,.50f*(1-m.Idle)*m.Master);
        Fill(470+dx,271,454,252,0xF7F4EB,.44f*(1-m.Master));
        float live=Curve(t,.52f,1);
        fade=live;
        float dy=(1-live)*16;
        Blit(Sheet.Live,470,536+dy);
        bool active=now.Ready && p.Enabled;
        for(int i=0;i<5;i++)
        {
            float height=active?6+(i==2?15:10)*(.5f+.5f*MathF.Sin(m.Clock*MathF.Tau+i*1.4f)):3;
            Fill(491+i*4.6f,562+dy-height/2,2.65f,height,active?Accent:0xA0A199);
        }
        Status(now,p,532,562+dy,White);
        if(active && now.Cycle>0)Fill(470,585+dy,Math.Clamp(now.Phase,0,1)*439,3,Accent);
        if(cut>-50 && cut<1010)
        {
            edge=960;fade=1;
            Picture(rossi?Sheet.RedWipe:jade?Sheet.JadeWipe:courier?Sheet.CourierWipe:Sheet.Wipe,new(cut-50,52,100,548));
        }
        fade=1;
    }
    private void Star(float x,float y,float size,float a,bool yellow) =>
        Picture(yellow?Sheet.Upper:Sheet.Light,new(x-size*.5f,y-size*.5f,size,size),a);
    private void Switch(PanelModel m,Zone z,float dx,float y,float value)
    {
        float h=m.Hover(z);
        if(z==Zone.KitOption)Fill(669,y-23,255,46,Accent,h*.18f);
        else
        {
            Fill(470+dx,y-44,4,83,Accent,h);
            Fill(481+dx,y-39,425,76,Accent,h*.08f);
        }
        float x=838+dx;
        Blit(Sheet.SwitchOff,x,y-16);
        Blit(rossi?Sheet.RedSwitch:jade?Sheet.JadeSwitch:courier?Sheet.CourierSwitch:Sheet.SwitchOn,x,y-16,value);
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
        Picture(Knob,new(head-8-h,218-2*h,16+2*h,20+4*h));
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
        Blit(Sheet.Minus,492+dx,y-16,!p.Enabled||!p.Idle&&(delay||!p.TravelAudio)||m.Can(less,p)||m.Busy?1:.44f,m.Hover(less)>.4f?Accent:White);
        Blit(Sheet.Plus,870+dx,y-16,!p.Enabled||!p.Idle&&(delay||!p.TravelAudio)||m.Can(plus,p)||m.Busy?1:.44f,m.Hover(plus)>.4f?Accent:White);
        Fill(546+dx,y-2.5f,302*a,5,Dark);
        for(int i=1;i<10 && i<a*10;i++)Fill(546+dx+i*30.2f-.5f,y-2.5f,1,5,White,.72f);
        Picture(Knob,new(at-9-h,y-11-2*h,18+2*h,22+4*h));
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
    private static int Advance(char c)=>c switch
    {
        ' '=>6,'·'=>9,'i'=>5,'t'=>7,'/'=>8,','=>6,'.'=>5,'-'=>9,_=>char.IsAsciiLetterOrDigit(c)?10:16
    };
    private static int TextWidth(string text)
    {
        int result=0;
        foreach(char c in text)result+=Advance(c);
        return result;
    }
    private float Type(ReadOnlySpan<char> str,float x,float middle,uint rgb,float scale=1)
    {
        foreach(char c in str)
        {
            if(c==' '){x+=6*scale;continue;}
            int index=Sheet.Symbols.IndexOf(c);
            if(index<0)index=Sheet.Symbols.IndexOf('?');
            int w=Advance(c);
            Picture(Sheet.Symbol(index),new(x+(w-20)*.5f*scale,middle-12*scale,20*scale,24*scale),1,rgb);
            x+=w*scale;
        }
        return x;
    }
    private void Status(NowPlaying live,PanelPrefs p,float x,float y,uint rgb)
    {
        string? issue=!p.Enabled?"已暂停":!p.Idle && !p.TravelAudio?null:live.AudioMissing?"演出音频暂不可用":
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
