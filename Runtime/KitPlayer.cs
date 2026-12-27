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
    private Task? retiring;
    private MotionKit? loading,wanted;
    internal bool Busy=>wanted!=null;
    internal string WorkerState=>job?.Status.ToString() ??
        (retiring is {IsCompleted:false}?"draining":"idle");
    internal void Choose(MotionKit value)
    {
        if(!Catalog.Kits.Contains(value))return;
        if(value==Active.Bank.Kit){Cancel();return;}
        wanted=value;
        if(job==null)Prepare(value);
    }
    private void Prepare(MotionKit value)
    {
        // A rapid macro sequence can return to the active kit and immediately
        // request another one. Keep at most one asset decoder in flight.
        if(retiring is {IsCompleted:false})return;
        retiring=null;
        loading=value;
        job=previous?.Bank.Kit==value?Task.FromResult(previous):Task.Run(()=>new KitPlayer(value));
    }
    internal void Cancel()
    {
        if(job!=null)retiring=job.ContinueWith(done=>{_=done.Exception;},TaskScheduler.Default);
        job=null;loading=wanted=null;
    }
    internal bool Apply(Action<KitPlayer> bind)
    {
        if(wanted==null)return false;
        if(job==null)Prepare(wanted);
        if(job is not {IsCompleted:true} done)return false;
        // Serialize background work. Never bind an obsolete result when
        // another equipment change or macro arrived during loading.
        if(wanted!=loading)
        {
            _=done.Exception;
            Prepare(wanted);
            return false;
        }
        job=null;loading=wanted=null;
        var next=done.GetAwaiter().GetResult();
        if(!next.SameRig(Active.Bank))throw new InvalidDataException("Incompatible kit rig");
        next.Graph.Clear();next.Cues.Reset();
        bind(next);
        previous=Active;
        Active=next;
        return true;
    }
}
