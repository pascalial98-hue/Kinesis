namespace Kinesis;

// Never prepare a second kit on the framework thread. Only data, motion
// search and per-kit clocks travel across this boundary. Host handles,
// graphics, audio and actor pointers stay with their respective owners.
internal sealed class KitPlayer
{
    internal readonly MotionBank Bank;
    internal readonly AnimationGraph Graph;
    internal readonly Performance Show;
    internal readonly CuePlayer Cues;
    internal KitPlayer(MotionKit kit)
    {
        Bank=new(kit);
        Show=new(Bank);
        Cues=new(Show);
        Graph=new(Bank);
        Graph.Search.Prepare(MotionProfile.Authored);
    }
    internal bool SameRig(MotionBank other)
    {
        if(Bank.Joints.Length!=other.Joints.Length)return false;
        for(int i=0;i<Bank.Joints.Length;i++)
        {
            var a=Bank.Joints[i];var b=other.Joints[i];
            if(a.Index!=b.Index || a.Name!=b.Name || a.Parent!=b.Parent || a.Part!=b.Part)return false;
        }
        return true;
    }
}

internal sealed class KitPicker(MotionKit initial)
{
    internal KitPlayer Active {get;private set;}=new(initial);
    private KitPlayer? previous;
    private Task<KitPlayer>? job;
    internal bool Busy=>job!=null;
    internal void Choose(MotionKit value)
    {
        if(Busy || value==Active.Bank.Kit || !Catalog.Kits.Contains(value))return;
        job=previous?.Bank.Kit==value?Task.FromResult(previous):Task.Run(()=>new KitPlayer(value));
    }
    internal void Cancel()
    {
        if(job!=null)_=job.ContinueWith(done=>{_=done.Exception;},TaskScheduler.Default);
        job=null;
    }
    internal bool Apply(Action<KitPlayer> bind)
    {
        if(job is not {IsCompleted:true} done)return false;
        job=null;
        var next=done.GetAwaiter().GetResult();
        if(!next.SameRig(Active.Bank))throw new InvalidDataException("Incompatible kit rig");
        next.Graph.Clear();next.Cues.Reset();
        bind(next);
        previous=Active;
        Active=next;
        return true;
    }
}
