namespace Kinesis;

// Only a verified local idle can use this path. Keep the wall-clock gap
// separate from the smaller deltas consumed by the graph and pose solver.
internal enum IdleRepair { None, Stall, Empty, Hidden, Timeout }

internal readonly record struct IdleStep(IdleRepair Kind,float Delta,int Steps,float Gap)
{
    internal bool Resolve(PhaseBridge bridge,in AnimationFrame prior,in Bindings live,
        bool jumping,bool jumpEnabled,float speed,out Playback binding,out JumpSignal cue,
        bool coveredThunder=false,bool pendingIdle03=false)
    {
        if(Kind==IdleRepair.Empty)
        {
            binding=prior.Input.Binding;
            cue=default;
            return true;
        }
        if(Steps==0){binding=default;cue=default;return false;}
        return bridge.TryMotion(live,jumping,jumpEnabled,speed,Delta,out binding,out cue,coveredThunder,pendingIdle03);
    }

    internal AnimationFrame Tick(AnimationGraph graph,in FrameInput input,Settings options,PlantHint foot)
    {
        var frame=graph.Tick(input,options,foot);
        for(int i=1;i<Steps && frame.Active && IdleContinuity.Standing(frame.State.Node);i++)
            frame=graph.Tick(input,options,foot);
        return frame;
    }
}

internal sealed class IdleContinuity
{
    private float gap;
    internal void Reset()=>gap=0;
    internal static bool Standing(Node node)=>node is Node.Idle or Node.PawIntro or Node.PawHold or Node.Story;

    internal IdleStep Plan(in AnimationFrame prior,in Bindings live,ObservedStride keys,
        float dt,float speed,bool localIdle,bool hidden=false)
    {
        bool empty=hidden || !live.Valid;
        bool seed=prior.State.Node==Node.Off && !empty;
        if(!localIdle || !(dt is >=.00035f and <=1f) || !(speed is >=0 and <=.05f) ||
           keys.Visual!=StrideKey.None || keys.Jump || keys.AutoRun ||
           live.Jump.Known || live.Blocked || live.HasMotion || live.NativeStrafe ||
           live.HasIdle && live.Select(false).Paw ||
           !seed && (!Standing(prior.State.Node) || prior.Aerial.Active || prior.Motion.Moving ||
               prior.Input.Input!=StrideKey.None || prior.Input.AutoRun || prior.Input.Jump.Known ||
               prior.Input.Travel.Active || prior.Input.Binding.Gait!=Gait.Idle ||
               prior.Input.Binding.Paw || prior.Input.Binding.Strafe!=0))
        {
            gap=0;
            return new(IdleRepair.None,dt,1,0);
        }
        gap=empty?gap+dt:0;
        if(gap>.250f)return new(IdleRepair.Timeout,dt,0,gap);
        if(hidden)return new(IdleRepair.Hidden,dt,0,gap);
        var kind=empty?IdleRepair.Empty:dt>.095f?IdleRepair.Stall:IdleRepair.None;
        // Never replay more than a quarter second after a long stall. One
        // real sample may advance the idle clock, never travel or input.
        float elapsed=Math.Min(.250f,dt);
        int steps=elapsed<=.095f?1:elapsed<=.19f?2:3;
        return new(kind,elapsed/steps,steps,gap);
    }
}
