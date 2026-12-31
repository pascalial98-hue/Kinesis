using System.Numerics;

namespace Kinesis;

internal sealed class LayoutChecks:IPageCanvas
{
    private bool shelf,lit,sign,portrait,badge,paused,pick;
    private int draws,master;
    private readonly record struct Quad(Slab Src,Slab Dst,float Opacity,uint Color);
    private List<Quad>? frame;
    private static void Check(bool pass,string reason)
    {
        if(!pass)throw new InvalidDataException(reason);
    }
    private static void Inside(Slab r,int w,int h)
    {
        if(!(r.X>=-.01f && r.Y>=-.01f && r.W>0 && r.H>0 && r.Right<=w+.01f && r.Bottom<=h+.01f))
            throw new InvalidDataException("unexpected rect "+r);
    }
    private static bool Contains(Slab tile,Slab src)=>src.W>0 && src.X>=tile.X-.01f && src.Y>=tile.Y-.01f &&
        src.Right<=tile.Right+.01f && src.Bottom<=tile.Bottom+.01f;
    private void Record(Slab src,Slab dst,uint rgb,float opacity)
    {
        Inside(dst,PanelModel.W,PanelModel.H);
        Check(opacity is >0 and <=1,"invalid opacity");
        draws++;
        frame?.Add(new(src,dst,opacity,rgb));
    }
    public void Fill(Slab dst,uint rgb,float opacity)=>Record(default,dst,rgb,opacity);
    public void Image(Slab src,Slab dst,float opacity,uint tint)
    {
        Inside(src,Sheet.W,Sheet.H);Record(src,dst,tint,opacity);
        if(src==Sheet.Shelf)shelf=dst==new Slab(0,52,300,548);
        if(src==Sheet.MasterOff || src==Sheet.MasterOn)
        {
            var button=PanelModel.Bounds(Zone.Master);
            Check(dst==button && dst.Right<=PanelModel.Rail && dst.Y>PanelModel.Bounds(Zone.Pick).Bottom,
                "master control moved away from its sidebar hit area");
            if(src==Sheet.MasterOff)master++;
        }
        if(src==Sheet.Chosen || src==Sheet.CourierBadge || src==Sheet.JadeBadge || src==Sheet.RedBadge)badge=true;
        if(src==Sheet.PauseHint)paused=true;
        if(src==Sheet.PickHint)pick=true;
        if(src==Sheet.Thumbnail)lit=dst==PanelArt.TileArt;
        if(src==Sheet.RedCard)lit=dst==PanelArt.RossiTile;
        if(src==Sheet.JadeCard)lit=dst==PanelArt.ZhuangTile;
        if(src==Sheet.CourierCard)lit=dst==PanelArt.GilbertaTile;
        if(src.X==Sheet.Jade.X && src.Y==Sheet.Jade.Y || src.X==Sheet.Paper.X && src.Y==Sheet.Paper.Y || src.X==Sheet.Courier.X && src.Y==Sheet.Courier.Y)portrait=true;
        if(Contains(Sheet.KelubiHero,src) || Contains(Sheet.CourierHero,src) || Contains(Sheet.JadeHero,src) || Contains(Sheet.RedHero,src))portrait=true;
        if(Math.Abs(src.X-Sheet.RedSign.X)<.01f && Math.Abs(src.Y-Sheet.RedSign.Y)<.01f ||
            Math.Abs(src.X-Sheet.JadeSign.X)<.01f && Math.Abs(src.Y-Sheet.JadeSign.Y)<.01f ||
            Math.Abs(src.X-Sheet.Sign.X)<.01f && Math.Abs(src.Y-Sheet.Sign.Y)<.01f ||
            Math.Abs(src.X-Sheet.CourierSign.X)<.01f && Math.Abs(src.Y-Sheet.CourierSign.Y)<.01f)sign=true;
    }
    private static void Motion(PanelTheme theme)
    {
        var prefs=new PanelPrefs(true,true,true,true,2,50,Theme:theme);
        var now=new NowPlaying("抬爪待机",2,.31f,true);
        var menu=new PanelModel();
        var quads=new List<Quad>();
        var art=new PanelArt(new LayoutChecks{frame=quads});
        var hero=theme switch {PanelTheme.Rossi=>Sheet.RedHero,PanelTheme.Gilberta=>Sheet.CourierHero,PanelTheme.Zhuang=>Sheet.JadeHero,_=>Sheet.KelubiHero};
        int peak=0;
        void Paint()
        {
            quads.Clear();
            art.Paint(menu,prefs,now);
            peak=Math.Max(peak,quads.Count);
        }
        Vector2 Center(Slab image)
        {
            var q=quads.Single(tile=>Contains(image,tile.Src));
            Check(q.Dst==new Slab(300,52,494,548),"portrait viewport shifted");
            // Follow a point on the artwork, even when only the source UVs change.
            return new(q.Dst.X+(image.X+image.W/2-q.Src.X)*q.Dst.W/q.Src.W,
                       q.Dst.Y+(image.Y+image.H/2-q.Src.Y)*q.Dst.H/q.Src.H);
        }
        Vector2 Portrait()
        {
            Paint();
            var center=Center(hero);
            if(prefs.Zhuang)
            {
                var origin=new Vector2(547,326);
                Check(Vector2.Dot(center-origin,Center(Sheet.JadeBack)-origin)<.001f,"jade layers moved together");
            }
            return center;
        }
        static bool Control(Quad q)=>q.Src==Sheet.Thumb || q.Src==Sheet.Reset || q.Src==Sheet.Plus ||
            q.Src==Sheet.Minus || q.Src==Sheet.Knob || q.Src==Sheet.CourierKnob || q.Src==Sheet.JadeKnob || q.Src==Sheet.RedKnob ||
            q.Src==Sheet.Live || q.Src==Sheet.MasterOn || q.Src is {W:20,H:24};
        static bool Dots(Quad q)=>Contains(Sheet.Dots,q.Src);

        // Binary-exact increments include both sides of the 48 s wrap.
        const int hz=32;
        var idle=new Vector2[48*hz+1];
        menu.Open(prefs);
        idle[0]=Portrait();
        var controls=quads.Where(Control).ToArray();
        var dots=quads.Where(Dots).ToArray();
        bool flowing=false;
        float maxShift=0;
        for(int i=1;i<idle.Length;i++)
        {
            menu.Advance(1f/hz,prefs,Zone.None);
            idle[i]=Portrait();
            Check(Vector2.Distance(idle[i-1],idle[i])<.8f,"portrait jump during playback or wrap");
            maxShift=Math.Max(maxShift,Vector2.Distance(idle[0],idle[i]));
            flowing|=!quads.Where(Dots).SequenceEqual(dots);
            Check(quads.Where(Control).SequenceEqual(controls),"ambient motion shifted controls");
        }
        Check(menu.Clock==0 && Vector2.Distance(idle[0],idle[^1])<.01f,"portrait time seam");
        Check(maxShift is >.15f and <20f && flowing,"missing or excessive ambient movement");
        Check(quads.Where(Dots).SequenceEqual(dots),"halftone time seam");

        // Subtract idle drift at exactly the same time. A moving sparkle
        // or ambient sway alone must not pass the pointer test.
        Vector2 previous=default,left=default,right=default;
        for(int i=1;i<=6*hz;i++)
        {
            if(i<=hz)menu.Aim(0,0);
            else if(i<=2*hz)menu.Aim(PanelModel.W-1,PanelModel.H-1);
            else if(i==2*hz+1)menu.Aim(float.NaN,float.NegativeInfinity);
            else menu.RestPointer();
            menu.Advance(1f/hz,prefs,Zone.None);
            var shift=Portrait()-idle[i];
            Check(shift.Length()<24 && Vector2.Distance(previous,shift)<7,"parallax jumped or escaped its margin");
            Check(quads.Where(Control).SequenceEqual(controls),"parallax shifted controls");
            if(i==hz)left=shift;
            if(i==2*hz)right=shift;
            previous=shift;
        }
        Check(Vector2.Distance(left,right)>.5f && previous.Length()<.1f,"pointer response or recovery missing");
        Check(peak<=192,"excessive motion geometry");

        menu.Click(Zone.Gearsets,prefs);
        menu.Gearsets.Owner=true;
        menu.Gearsets.Preview=true;
        menu.Gearsets.Entry="1,3,8-12";
        Paint();
        static bool Editor(Quad q)=>q.Dst.X>=PanelModel.Rail && q.Dst.Y>=PanelModel.Top;
        var editor=quads.Where(Editor).ToArray();
        menu.Aim(377,565);
        for(int i=0;i<hz;i++)menu.Advance(1f/hz,prefs,Zone.None);
        Paint();
        Check(editor.Length>0 && quads.Where(Editor).SequenceEqual(editor) && !quads.Any(Dots),"gearset editor moved");
        prefs=prefs with {Enabled=false};
        menu.Open(prefs);
        Paint();
        var neutral=quads.Where(Dots).ToArray();
        for(int i=0;i<hz;i++)menu.Advance(1f/hz,prefs,Zone.None);
        Paint();
        Check(!quads.Any(q=>Contains(hero,q.Src)) && !quads.Where(Dots).SequenceEqual(neutral),"neutral theme motion");
        Console.WriteLine($"OK {theme} motion, idle excursion {maxShift:F2} px, pointer range {Vector2.Distance(left,right):F2} px, peak {peak} quads.");
    }
    internal static void Run()
    {
        var c=new Configuration{Kit="sweetpie",KitChosen=true};
        c.KitHeightsCm["second"]=3.1f;
        c.KitHeightsCm["sweetpie"]=-1.7f;
        c.KitHeightsCm["bad"]=float.NaN;
        c.Normalize();
        Check(c.Kit=="kelubi" && c.KitChosen && c.HeightCm==-1.7f && c.KitHeightsCm.Count==2,"retired alias");
        c.HeightCm=27;
        Check(c.HeightCm==10 && c.KitHeightsCm["second"]==3.1f,"cross-kit save");
        c.HeightCm=0;Check(c.KitHeightsCm.Count==1,"cross-kit reset");
        c.KitHeightsCm["kelubi"]=2;
        c.KitHeightsCm["sweetpie"]=-4;
        c.Normalize();Check(c.HeightCm==2 && c.KitHeightsCm.Count==2,"legacy overwrote new");
        c.Kit="unavailable";c.Normalize();Check(!c.KitChosen && c.Kit=="kelubi","missing kit");
        var first=PanelModel.Banner(0);
        var second=PanelModel.Banner(1);
        var third=PanelModel.Banner(2);
        var fourth=PanelModel.Banner(3);
        Check(first==PanelModel.Bounds(Zone.Pick) && second==PanelModel.Bounds(Zone.PickGilberta) && third==PanelModel.Bounds(Zone.PickZhuang) &&
            first.Bottom<second.Y && second.Bottom<third.Y && third.Bottom<fourth.Y && fourth.Bottom<PanelModel.Bounds(Zone.Master).Y &&
            first.W==second.W && second.W==third.W && fourth==PanelModel.Bounds(Zone.PickRossi) && third.W==fourth.W && fourth.Right<=PanelModel.Rail,
            "Banner spacing or position");
        for(var z=Zone.Close;z<Zone.Count;z++)
        {
            var a=PanelModel.Bounds(z);
            Inside(a,PanelModel.W,PanelModel.H);
            for(var v=z+1;v<Zone.Count;v++)
            {
                var b=PanelModel.Bounds(v);
                Check(a.X>=b.Right || a.Right<=b.X || a.Y>=b.Bottom || a.Bottom<=b.Y,"overlap "+z+" and "+v);
            }
        }
        var tiles=typeof(Sheet).GetFields(System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)
            .Where(f=>f.FieldType==typeof(Slab)).Select(f=>(Slab)f.GetValue(null)!)
            .Concat(Enumerable.Range(0,Sheet.Symbols.Length).Select(Sheet.Symbol)).Concat(Enumerable.Range(0,11).Select(Sheet.Number)).ToArray();
        for(int i=0;i<tiles.Length;i++)
        {
            var a=tiles[i];Inside(a,Sheet.W,Sheet.H);
            foreach(var b in tiles.Skip(i+1))
                Check(a.X>=b.Right || a.Right<=b.X || a.Y>=b.Bottom || a.Bottom<=b.Y,"atlas conflict "+a+" vs "+b);
        }
        for(int n=1;n<=GearsetPage.Last;n++)
        {
            var a=GearsetPage.Bounds(n);
            Inside(a,PanelModel.W,PanelModel.H);
            Check(a.X>=PanelModel.Rail && a.Y>=PanelModel.Top,"gearset editor over library");
            var field=GearsetPage.Field;
            Check(a.X>=field.Right || a.Right<=field.X || a.Y>=field.Bottom || a.Bottom<=field.Y,"gearset input overlap");
            for(int j=n+1;j<=GearsetPage.Last;j++)
            {
                var b=GearsetPage.Bounds(j);
                Check(a.X>=b.Right || a.Right<=b.X || a.Y>=b.Bottom || a.Bottom<=b.Y,"gearset overlap");
            }
        }
        foreach(char ch in "装备联动编号当前暂无仅角色选择绑定小刻洁尔佩塔庄方宜解除未请先登录切换时自动切换动作套装已暂停启用后生效宏命令/kinesiskit返回设置规则添加编辑删除确认输入至例在上一下页其他保存+,.-")
            Check(Sheet.Symbols.Contains(ch),"gearset glyph "+ch);
        foreach(char ch in "洛茜步行跳步轻快旋刀反应驻足环顾庄方宜化雷疾行天师仪投影抱小兽悬坐驻足回望离杖落地乘杖起飞法杖飞行放松起势放松站立待机演出回眸闭目套装加载失败切换集体动作暂停等待")
            Check(Sheet.Symbols.Contains(ch),"missing glyph "+ch);
        var inspect=new LayoutChecks();
        var art=new PanelArt(inspect);
        foreach(var which in new[]{Zone.Pick,Zone.PickGilberta,Zone.PickZhuang,Zone.PickRossi})
        foreach(int rate in new[]{15,30,60,90,144,240})
        {
            var menu=new PanelModel();
            var settings=new PanelPrefs(false,true,true,true,2,50);
            var live=new NowPlaying("抬爪待机",2,.31f,true);
            menu.Open(settings);
            void Tick()
            {
                inspect.shelf=inspect.lit=inspect.sign=inspect.portrait=false;
                inspect.paused=inspect.pick=inspect.badge=false;
                inspect.master=0;
                art.Paint(menu,settings,live);
                Check(inspect.master==1 && menu.Can(Zone.Master,settings),"missing or duplicated global switch");
                Check(inspect.shelf,"missing persistent shelf");
                if(menu.Reveal==0)
                {
                    Check(!inspect.lit && !inspect.portrait && !inspect.sign && !inspect.badge,"art leaked at rest");
                    Check(inspect.paused==!settings.Enabled && inspect.pick==(settings.Enabled&&!settings.Chosen),"wrong library prompt");
                }
                if(menu.Reveal==1)Check(inspect.lit && inspect.sign && inspect.portrait,$"detail incomplete lit={inspect.lit}, name={inspect.sign}, main={inspect.portrait}");
            }
            Tick();
            var selected=menu.Click(which,menu.Click(Zone.Master,settings));
            Check(!selected.Chosen && !selected.Enabled && !menu.InKit,"paused selection");
            settings=menu.Click(which,menu.Click(Zone.Master,selected));
            Check(settings.Enabled && menu.Busy && !menu.Can(Zone.Idle,settings),"toggle while revealing");
            for(int i=0;i<rate;i++)
            {
                menu.Advance(1f/rate,settings,Zone.None);
                Tick();
            }
            Check(!menu.Busy && menu.Reveal==1,"incomplete transition");
            for(int i=-100;i<=100;i++)
            {
                settings=settings with {Height=i/10f,Volume=Math.Abs(i),Delay=1+Math.Abs(i)*.14f};
                Tick();
            }
            settings=menu.Click(Zone.Close,settings);menu.Open(settings);Tick();
            Check(menu.Reveal==1 && !menu.Closed,"reset on open");
            var saved=settings;
            settings=menu.Click(Zone.Master,settings);
            for(int i=0;i<rate;i++){menu.Advance(1f/rate,settings,Zone.None);Tick();}
            Check(menu.Reveal==0 && !menu.InKit && !menu.Busy && !menu.Can(Zone.Pick,settings),"still themed after pause");
            menu.Open(settings);Tick();
            Check(!menu.InKit && menu.Reveal==0 && settings.Chosen,"paused reopening");
            settings=menu.Click(Zone.Master,settings);
            for(int i=0;i<rate;i++){menu.Advance(1f/rate,settings,Zone.None);Tick();}
            Check(settings==saved && menu.InKit && menu.Reveal==1,"resume lost saved kit or preferences");
        }
        foreach(var theme in Enum.GetValues<PanelTheme>())Motion(theme);
        Console.WriteLine($"OK UI bounds, persistent global switch, neutral pause and restore, selection, kit migration and height isolation. {inspect.draws} draw operations.");
    }
}
