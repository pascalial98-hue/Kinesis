namespace Kinesis;

internal readonly record struct ShareTarget(Guid Collection,string Root,string Issue="");
internal interface ISharePen
{
    ShareTarget Lookup();
    string[] Resolve(string[] paths);
    int Register(Guid collection,Dictionary<string,string> files);
    int Remove(Guid collection);
    void Note(string text);
}

// Poll only while the feature is wanted. A file task never calls game IPC and
// cannot apply a result to the collection it happened to start in.
internal sealed class Idle03Share(ISharePen pen,Func<string,byte,MotionKit,int,Task<Dictionary<string,string>>> prepare)
{
    private Task<Dictionary<string,string>>? pending;
    private string root="";
    private Guid lease;
    private string[] paths=[];
    private long checkAt;
    private byte lastPreferred;
    private MotionKit? lastKit;
    private int lastBody;
    internal int Body {get;private set;}
    internal MotionKit? Kit {get;private set;}
    internal bool Mounted {get;private set;}
    internal byte Slot {get;private set;}
    internal bool HasLease=>lease!=Guid.Empty;
    internal string Status {get;private set;}="未启用";
    private void Report(string text)
    {
        if(Status==text)return;
        Status=text;
        pen.Note(text);
    }

    internal void Close()
    {
        Mounted=false;
        if(lease==Guid.Empty)return;
        try
        {
            int result=pen.Remove(lease);
            if(result is not (0 or 1 or 2 or 3)){Report("撤销失败 "+result);return;}
            lease=Guid.Empty;
            pen.Note($"本机 {Slot:D2} 临时映射已撤销");
        }
        catch(Exception){Report("等待撤销");}
    }

    internal void Tick(bool wanted,long now,byte preferred=3,MotionKit? kit=null,int body=Midlander.Reference)
    {
        kit??=Catalog.First;
        if(wanted && (lastPreferred!=preferred || lastKit!=kit || lastBody!=body))
        {lastPreferred=preferred;lastKit=kit;lastBody=body;checkAt=0;}
        wanted&=Midlander.Supports(body);
        if(!wanted)
        {
            if(Mounted || now>=checkAt)Close();
            if(!HasLease){Status="未启用";checkAt=0;}
            else if(now>=checkAt)checkAt=now+1500;
            return;
        }
        if(now<checkAt)return;
        checkAt=now+1500;
        try
        {
            var target=pen.Lookup();
            if(HasLease && (!Mounted || target.Collection!=lease || Slot!=preferred || Kit!=kit || Body!=body || !StringComparer.OrdinalIgnoreCase.Equals(target.Root,root)))
            {
                Close();
                if(HasLease)return;
            }
            if(target.Collection==Guid.Empty){Report(target.Issue);return;}
            if(!Idle03Files.Supported(preferred,body))
            {
                if(pending is not {IsCompleted:false})pending=null;
                Report(body==301 && preferred>4?"请选 01–04":"请换站姿");
                return;
            }
            if(pending==null || Slot!=preferred || Kit!=kit || Body!=body || !StringComparer.OrdinalIgnoreCase.Equals(target.Root,root))
            {
                // Never race two builds in the shared, content-addressed folder.
                if(pending is {IsCompleted:false}){checkAt=now+100;Report("准备资源");return;}
                Slot=preferred;
                Kit=kit;
                Body=body;
                root=target.Root;
                paths=[];
                pending=prepare(root,Slot,kit,body);
            }
            if(!pending.IsCompleted){checkAt=now+100;Report("准备资源");return;}
            var files=pending.GetAwaiter().GetResult();
            if(paths.Length==0)paths=files.Keys.ToArray();
            if(!HasLease)
            {
                string[] before=pen.Resolve(paths);
                if(before.Length!=paths.Length){Report("解析失败");return;}
                for(int i=0;i<paths.Length;i++)
                    if(!StringComparer.OrdinalIgnoreCase.Equals(before[i],paths[i]))
                    {
                        string reason=paths[i]==Idle03Files.ForSlot(Idle03Files.Start,Slot,Body) ||
                            paths[i]==Idle03Files.ForSlot(Idle03Files.Loop,Slot,Body)?$"{Slot:D2} 已占用":"资源冲突";
                        if(Status!=reason)pen.Note("保留原有替换 "+paths[i]);
                        Report(reason);
                        return;
                    }
                lease=target.Collection;
                int rc=pen.Register(lease,files);
                if(rc is not (0 or 1)){Close();Report("注册失败 "+rc);return;}
            }
            var actual=pen.Resolve(paths);
            if(actual.Length!=paths.Length || !actual.Select((s,i)=>StringComparer.OrdinalIgnoreCase.Equals(
                s.Replace('/','\\'),files[paths[i]].Replace('/','\\'))).All(equal=>equal))
            {
                Close();
                Report("映射未生效");
                return;
            }
            if(!Mounted)pen.Note($"{kit.Title} c{Body:D4} 按游戏保存的站姿 {Slot:D2} 注册，已回读 {paths.Length} 条映射");
            Mounted=true;
            checkAt=now+1000;
            Report("已注册");
        }
        catch(Exception ex)
        {
            Close();
            bool asset=pending?.IsFaulted==true;
            if(asset){pending=null;checkAt=now+10000;}
            string error=asset?"资源失败":"接口异常";
            if(Status!=error)pen.Note($"{error} {ex.GetType().Name}");
            Report(error);
        }
    }
}

internal enum Idle03Action { None,Hold,Request,Native }
internal sealed class Idle03Gate
{
    private float wait;
    private bool requested,deferred;
    internal bool Started=>requested;
    internal float Waited=>wait;
    internal void PauseCountdown(){if(!requested)wait=0;}
    internal bool Native {get;private set;}
    internal bool Awaiting=>requested && !Native;
    private Playback cursor;
    private float gap;
    internal void Reset(){Native=requested=deferred=false;wait=gap=0;cursor=default;}
    // Use the PAP as a clock. Do not expose the engine's underlying
    // standing blend to the local skeleton between start and loop.
    internal Playback Follow(Playback clip,bool standingStill,float dt)
    {
        if(!standingStill){gap=0;return cursor=default;}
        if(clip.Paw){gap=0;return cursor=clip;}
        gap+=dt;
        if(!cursor.Paw || gap>.10f)return cursor=default;
        float t=Math.Min(cursor.Length,cursor.ClipSeconds+dt);
        return cursor=cursor with {ClipSeconds=t,Phase=cursor.PawLoop?1:t/cursor.Length};
    }
    // Only the Kinesis timer can start an idle. If FF selected 03 by itself,
    // ask for neutral once during the wait. Once started, respect manual changes.
    internal Idle03Action Step(bool ready,bool eligible,bool moved,bool loaded,float dt,float delay,bool earlySlot=false)
    {
        if(!ready || moved){Reset();return Idle03Action.None;}
        if(!eligible){PauseCountdown();Native=false;return Idle03Action.None;}
        if(requested)
        {
            Native=loaded;
            return loaded?Idle03Action.Native:Idle03Action.None;
        }
        wait+=Math.Clamp(dt,0,.095f);
        if(wait+.00001f>=delay)
        {
            requested=true;
            return Idle03Action.Request;
        }
        if(!deferred && (loaded || earlySlot))
        {
            deferred=true;
            return Idle03Action.Hold;
        }
        return Idle03Action.None;
    }
}
