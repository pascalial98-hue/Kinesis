namespace Kinesis;

internal sealed class LayoutChecks:IPageCanvas
{
    private bool shelf,lit,sign,portrait,badge,paused,pick;
    private int draws,master;
    private static void Check(bool pass,string reason)
    {
        if(!pass)throw new InvalidDataException(reason);
    }
    private static void Inside(Slab r,int w,int h)
    {
        Check(r.X>=-.01f && r.Y>=-.01f && r.W>0 && r.H>0 && r.Right<=w+.01f && r.Bottom<=h+.01f,"unexpected rect "+r);
    }
    public void Fill(Slab dst,uint rgb,float opacity)
    {
        Inside(dst,PanelModel.W,PanelModel.H);
        Check(opacity is >0 and <=1,"invalid opacity");
        draws++;
    }
    public void Image(Slab src,Slab dst,float opacity,uint tint)
    {
        Inside(src,Sheet.W,Sheet.H);Fill(dst,tint,opacity);
        if(src==Sheet.Shelf)shelf=dst==new Slab(0,52,300,548);
        if(src==Sheet.MasterOff || src==Sheet.MasterOn)
        {
            var button=PanelModel.Bounds(Zone.Master);
            Check(dst==button && dst.Right<=PanelModel.Rail && dst.Y>PanelModel.Bounds(Zone.Pick).Bottom,
                "master control moved away from its sidebar hit area");
            if(src==Sheet.MasterOff)master++;
        }
        if(src==Sheet.Chosen || src==Sheet.CourierBadge)badge=true;
        if(src==Sheet.PauseHint)paused=true;
        if(src==Sheet.PickHint)pick=true;
        if(src==Sheet.Thumbnail)lit=dst==PanelArt.TileArt;
        if(src==Sheet.CourierCard)lit=dst==PanelArt.GilbertaTile;
        if(src.X==Sheet.Paper.X && src.Y==Sheet.Paper.Y || src.X==Sheet.Courier.X && src.Y==Sheet.Courier.Y)portrait=true;
        if(Math.Abs(src.X-Sheet.Sign.X)<.01f && Math.Abs(src.Y-Sheet.Sign.Y)<.01f ||
            Math.Abs(src.X-Sheet.CourierSign.X)<.01f && Math.Abs(src.Y-Sheet.CourierSign.Y)<.01f)sign=true;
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
        var teaser=PanelModel.Banner(2);
        Check(first==PanelModel.Bounds(Zone.Pick) && second==PanelModel.Bounds(Zone.PickGilberta) &&
            first.Bottom<second.Y && second.Bottom<teaser.Y && teaser.Bottom<PanelModel.Bounds(Zone.Master).Y &&
            first.W==second.W && second.W==teaser.W && teaser.Right<=PanelModel.Rail,
            "Banner spacing or position");
        for(var z=Zone.Close;z<Zone.Count;z++)
        {
            var a=PanelModel.Bounds(z);
            Inside(a,PanelModel.W,PanelModel.H);
            Check(a.X>=teaser.Right || a.Right<=teaser.X || a.Y>=teaser.Bottom || a.Bottom<=teaser.Y,"active teaser "+z);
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
        foreach(char ch in "离杖落地乘杖起飞法杖飞行放松起势放松站立待机演出回眸闭目套装加载失败切换集体动作暂停等待")
            Check(Sheet.Symbols.Contains(ch),"missing glyph "+ch);
        var inspect=new LayoutChecks();
        var art=new PanelArt(inspect);
        foreach(bool courier in new[]{false,true})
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
            var selected=menu.Click(Zone.Pick,menu.Click(Zone.Master,settings));
            Check(!selected.Chosen && !selected.Enabled && !menu.InKit,"paused selection");
            settings=menu.Click(Zone.Pick,menu.Click(Zone.Master,selected));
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
        Console.WriteLine($"OK UI bounds, persistent global switch, neutral pause and restore, selection, kit migration and height isolation. {inspect.draws} draw operations.");
    }
}
