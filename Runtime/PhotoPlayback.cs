using static Kinesis.MotionMath;

namespace Kinesis;

// GPose uses a copy of the player. Neither the target nor a match by name
// establishes ownership. Only the dedicated player slot can be admitted.
internal readonly record struct PhotoOwner(uint Player,uint Zone)
{
    internal const ushort Slot=201;
    internal bool Valid=>Player is not (0 or 0xe0000000) && Zone!=0;
    internal bool Accepts(ushort slot,uint original,ulong ownerId,ulong copyId)=>
        Valid && slot==Slot && original==Player &&
        (ownerId is 0 or ulong.MaxValue || copyId is 0 or ulong.MaxValue || ownerId==copyId);
}

// Overall speed covers explicit timeline pauses. Per-character pose stops
// can also leave it at 1, in which case the base control's cursor stands still.
// No wall time is charged to a frozen, invisible or rebuilding rig.
internal readonly record struct PhotoBeat(float Speed,float Time=-1,float Length=0)
{
    internal bool HasCursor=>Length>.001f && float.IsFinite(Length) && Time>=0 && Time<=Length+.002f;
    internal bool Stopped=>!(Speed>0 && float.IsFinite(Speed));
}

internal struct PhotoClock
{
    private PhotoBeat previous;
    private bool seen;
    private float quiet;
    internal bool Paused {get;private set;}
    internal float Step(in PhotoBeat beat,float seconds)
    {
        var before=previous;
        previous=beat;
        bool first=!seen;
        seen=true;
        bool cursor=!first && beat.HasCursor && before.HasCursor && before.Length==beat.Length;
        bool still=cursor && beat.Time==before.Time;
        float dt=seconds is >0 and <.25f ? seconds:0;
        quiet=still?quiet+dt:0;
        // A duplicate sample (e.g. the renderer ticking above the native
        // animation frequency) must not repeatedly stop and reopen audio.
        Paused=beat.Stopped || quiet>=.055f;
        if(first || beat.Stopped || still || dt==0)return 0;
        float step=Math.Min(.09f,dt*Math.Min(beat.Speed,4));
        if(cursor)
        {
            float change=beat.Time-before.Time;
            if(change<0)change+=beat.Length;
            // Looping is fine. A host seek or a different native take is
            // not permission to seek the performance or fire missed cues.
            if(change is >=.00035f and <=.09f && change<=Math.Max(.02f,step*3.5f))return change;
        }
        return step;
    }
}

// The source is the last body that actually reached the local renderer.
// The copy never requests movement, input, ground projection or camera data.
internal sealed class PhotoPlayback(MotionBank bank)
{
    internal const int FadeLimitMs=4500;
    private PhotoOwner origin;
    private AnimationFrame saved;
    private long stamp;
    private StateKey state;
    private PoseTree initial;
    private AerialFrame ride;
    private double releaseStart;
    private TurnClip? turn;
    private Warp sourceWarp;
    private double lifetime,age,clock,section,phase;
    private float heading,visualYaw,seatHeading,rate,join,depth;
    private int cycle;
    private bool matched;
    internal bool Open {get;private set;}
    internal bool ValidFor(PhotoOwner id)=>Open && id.Valid && id==origin;
    internal bool HasSource=>saved.Active;
    internal void Clear()
    {
        Open=false;origin=default;saved=default;stamp=0;
        ride=default;initial=default;state=default;turn=null;matched=false;
    }

    internal void Remember(in AnimationFrame frame,PhotoOwner id,long now)
    {
        if(Open || !id.Valid || !frame.Active)return;
        // Entering the camera can cancel sprint a couple of ticks before
        // GPose is reported. Don't suppress a real dismount already in progress.
        if(frame.Aerial is { Exiting:true,Release:<.06f } && saved.Aerial is {Active:true,Exiting:false} &&
           id==origin && now-stamp is >=0 and <=85)return;
        origin=id;stamp=now;saved=frame;
    }

    internal bool Enter(PhotoOwner id,long now,bool idle)
    {
        if(Open || !id.Valid)return false;
        bool fresh=origin==id && now-stamp is >=0 and <=FadeLimitMs && saved.Active &&
            (idle || saved.State.Group!=Branch.Performance);
        var last=fresh?saved:default;
        saved=default;origin=id;Open=true;
        lifetime=section=releaseStart=0;join=0;
        state=fresh?last.State:new(Node.Idle,Gait.Idle,PivotMode.None,Side.Right,1);
        matched=fresh && last.GaitChange;
        initial=last.Tree with {JoinSeconds=0};
        sourceWarp=last.Warp;
        depth=fresh?last.Depth:1;
        visualYaw=heading=Wrap(last.Warp.Heading-last.Input.RigYaw)*last.Warp.Authority;
        turn=state.Turning && last.Tree.Root.Valid?bank.Turns.Get(TurnBank.Kind(state),state.Side):null;
        ride=bank.Kit.HasAerial?last.Aerial:default;
        seatHeading=ride.Active?Wrap(ride.Heading-last.Input.RigYaw):0;
        phase=initial.Basis.Phase;
        rate=initial.Basis.Rate is >.05f and <5?initial.Basis.Rate:1/GroundGait.Period();
        age=last.Age;
        clock=state.Group==Branch.Jump?initial.Basis.Low.Seconds:
            state.Node==Node.Idle?age:turn!=null?initial.Root.Time:initial.Action.Seconds;
        cycle=state.Node==Node.Story?Math.Max(last.Cycle,1):0;
        return fresh;
    }

    private Gait GroundGait=>state.Moving?state.Gait:Gait.Idle;
    private float Offset(float seconds)
    {
        if(turn==null)return heading;
        float at=initial.Root.Angle;
        float finish=state.Gait==Gait.Run && state.Node==Node.Pivot?JogTurn.End:turn.Clip.Duration;
        float range=turn.Angle(finish)-at;
        float u=range>.001f?Unit((turn.Angle(seconds)-at)/range):
            Ease((seconds-initial.Root.Time)/Math.Max(.01f,finish-initial.Root.Time));
        return heading+sourceWarp.TurnLeft*u;
    }

    private void Switch(Node next,double extra=0)
    {
        var gait=next is Node.Stride or Node.Land?state.Gait:Gait.Idle;
        bool jumped=state.Group==Branch.Jump;
        if(turn!=null)heading+=sourceWarp.TurnLeft;
        turn=null;sourceWarp=default;depth=1;matched=false;
        state=new(next,gait,PivotMode.None,state.Side,state.Serial==int.MaxValue?1:state.Serial+1);
        cycle=next==Node.Story?1:0;
        age=clock=section=Math.Max(0,extra);
        join=next==Node.Land?.092f:jumped?gait==Gait.Idle?.205f:.164f:next==Node.Story?.075f:.12f;
        if(jumped || gait==Gait.Idle)
        {
            rate=1/gait.Period();
            phase=gait==Gait.Idle?0:Frac(StrideClock.Centre(gait)+(state.Side==Side.Left?.5f:0));
        }
        initial=default;
        if(next==Node.Land)
        {
            var clip=bank.Jumps.Land(gait,state.Side,false);
            initial=new(new(new(clip,0,1),default,0,default,0,1/clip.Duration,1),default,Layers.Full,join);
        }
        if(next is Node.PawIntro or Node.Story)
            initial=initial with {Action=new(next==Node.PawIntro?bank.Theatre.Intro:bank.Theatre.Story,0,1),Mask=Layers.Full};
    }

    private static Take Advance(in Take take,double seconds)
    {
        if(take.Clip is not {} clip || seconds==0)return take;
        double t=take.Seconds+seconds*take.Rate;
        return take with {Seconds=(float)(take.Loop?t%clip.Duration:Math.Min(t,clip.Duration))};
    }

    private void Tick(float delta,in Settings settings)
    {
        if(!settings.AutoPaw && state.Group==Branch.Performance)Switch(Node.Idle);
        if(delta==0)return;
        lifetime+=delta;age+=delta;section+=delta;
        phase=(phase+rate*(double)delta)%1;
        if(state.Group==Branch.Jump)
        {
            // There is no new ground event for the copy. Complete the
            // airborne phrase once, then follow its own landing and recovery.
            var low=initial.Basis.Low;
            float speed=float.Lerp(low.Rate,1,Ease((float)section/.12f));
            clock+=delta*speed;
            if(state.InAir)
            {
                double left=state.Node==Node.Fall?.45-section:Math.Min(low.Clip!.Duration,1.104f)-clock;
                if(initial.BrakeWeight>.05f)left=Math.Min(left,.22*(1-initial.BrakeWeight)-section);
                if(left<=0)Switch(Node.Land,-left);
            }
            else if(clock>=low.Clip!.Duration)Switch(state.Gait==Gait.Idle?Node.Idle:Node.Stride);
            return;
        }
        var a=initial.Action;
        clock+=delta*(double)(a.Rate>0?a.Rate:1);
        if(state.Node==Node.Idle && ride.IsThunder)clock=0;
        else if(state.Node==Node.Idle && settings.AutoPaw && clock>=settings.IdleDelay)
            Switch(Node.PawIntro,clock-settings.IdleDelay);
        else if(a.Clip is {} part)
        {
            float end=state is {Node:Node.Pivot,Gait:Gait.Run}?JogTurn.End:part.Duration;
            if(clock<end)return;
            if(state.Node is Node.Story or Node.PawHold)
            {
                clock-=end;age=clock;
                if(state.Node==Node.Story)cycle=cycle==int.MaxValue?1:cycle+1;
            }
            else if(state.Node==Node.PawIntro || state is {Node:Node.Brake,Gait:Gait.Sprint} &&
                    bank.Kit.Rest==RestStyle.Paw && settings.AutoPaw)
                Switch(Node.Story,clock-end);
            else Switch(state.Moving?Node.Stride:Node.Idle);
        }
    }

    private PoseTree Sample(float p)
    {
        var basis=initial.Basis;
        var sources=initial.Sources;
        if(state.Group==Branch.Jump)
        {
            var low=basis.Low;
            float t=(float)(low.Loop?clock%low.Clip!.Duration:clock);
            var speed=float.Lerp(low.Rate,1,Ease((float)section/.12f));
            var high=basis.High.Clip==null?default:basis.High with {Seconds=t,Rate=speed};
            basis=basis with {Low=low with {Seconds=t,Rate=speed},High=high,
                Rate=speed/low.Clip!.Duration,Phase=Frac(t/low.Clip.Duration)};
            return initial with {Basis=basis,JoinSeconds=join};
        }
        if(basis.Low.Clip==null)
        {
            var clip=bank.Cycle(GroundGait);
            basis=new(new(clip,p*clip.Duration,rate*clip.Duration,true),default,0,default,p,rate,1);
        }
        else
        {
            // Keep speed blends and the authored left/right gait. A native
            // strafe is unavailable on the idle copy, so use its base cycle.
            float settle=1-Ease((float)section/.32f);
            var dir=basis.Direction;
            basis=basis with {Low=Advance(basis.Low,section),High=Advance(basis.High,section),
                Direction=dir with {Bend=dir.Bend*settle,Slope=dir.Slope*settle},Phase=p};
            sources=sources.Side.Clip==null?default:sources with {
                Entry=default,Live=0,Side=Advance(sources.Side,section)};
        }
        var act=initial.Action;
        Layers mask=initial.Mask;
        if(act.Clip is {} c)
        {
            float seconds=(float)clock;
            act=act with {Seconds=seconds,Rate=act.Rate>0?act.Rate:1};
            if(section>0)
            {
                mask=BlendTree.ActionMask(state,c.Duration,seconds,act.Rate,depth,true,bank.Kit.Rossi);
                if(matched && state is {Node:Node.Downshift,Gait:Gait.Walk})
                    mask=GaitTransfer.Mask(c.Duration-seconds);
                if(matched && state is {Node:Node.Pivot,Gait:Gait.Run,Mode:PivotMode.Curve})
                    mask=mask with {Legs=JogTurn.Influence(seconds)};
                if(state.Node==Node.Brake && state.Gait!=Gait.Sprint)
                {
                    float amount=Math.Min(initial.Mask.Core,Ease((c.Duration-seconds)/.265f));
                    mask=new(amount,amount,amount);
                }
            }
        }
        var root=turn==null?default:section==0?initial.Root:turn.At((float)clock);
        float brake=initial.BrakeWeight*(1-Ease((float)section/.135f));
        // A frozen copy retains the exact incoming layer weights. Both
        // handoffs advance from the photo clock alone after it resumes.
        var landing=Advance(initial.Landing,section);
        float mix=landing.Clip==null?0:section==0?initial.LandingMix:JogTurn.LandingWeight(state.Mode,(float)clock);
        var exit=initial.WalkOff;
        if(exit.Active)
        {
            exit=exit with {Source=Advance(exit.Source,section),Age=exit.Age+(float)section};
            if(!exit.Active)exit=default;
        }
        return new(basis,act,mask,join,brake>0?Advance(initial.BrakeLead,section):default,brake,
            root,sources,landing,mix,exit,initial.Timing);
    }

    internal AnimationFrame Play(in FrameInput placement,float delta,Settings options)
    {
        if(!Open || !placement.Valid || delta is not (>=0 and <=.095f))return default;
        Tick(delta,options);
        float p=(float)phase;
        var input=new FrameInput(placement.Dt,placement.Position,placement.Height,placement.Scale,
            placement.Facing,placement.RigYaw,float.NaN,new(GroundGait,p),StrideKey.None);
        if(initial.Skip.Active)initial=initial with {Skip=initial.Skip.Advance(delta,!options.SkipEnabled)};
        var tree=Sample(p) with {Skip=initial.Skip};
        // Use the same angular limit as the live graph. Carry any residual
        // through a handoff instead of snapping on the last turn sample.
        float maxYaw=delta*(state.Gait==Gait.Sprint?23.4f:21.8f);
        visualYaw+=Math.Clamp(Offset((float)clock)-visualYaw,-maxYaw,maxYaw);
        float yaw=Wrap(visualYaw);
        float calm=1-Ease((float)section/.26f);
        var warp=new Warp(Wrap(input.RigYaw+yaw),Math.Abs(yaw)>.000001f?1:0,
            sourceWarp.Look*calm,default,1,sourceWarp.Impact*calm,sourceWarp.Lean*calm);
        AerialFrame staff=default;
        if(ride.Active)
        {
            // Carry an already selected return even when switching the effect
            // off was what initiated it. A local toggle must not skip the jump.
            if(ride.IsThunder && !ride.Exiting && !options.ThunderEnabled)
            {
                releaseStart=lifetime;
                ride=ride with {Release=0,Thunder=GroundGait switch
                {Gait.Idle=>ThunderMode.Stand,Gait.Sprint=>ThunderMode.Sprint,_=>ThunderMode.Jog}};
            }
            double release=ride.Exiting?ride.Release+lifetime-releaseStart:-1;
            if(ride.IsThunder)
            {
                if(release>=ThunderClock.Duration(ride.Thunder,ride.EarlyReturn) && lifetime>releaseStart)ride=default;
                else
                {
                    float from=Math.Max(12,ride.Release*60);
                    float aligned=seatHeading+Wrap(yaw-seatHeading)*Ease(((float)release*60-from)/Math.Max(1,43-from));
                    staff=ThunderClock.Sample(bank.Thunder!,ride.Serial,ride.Side,ride.Age+lifetime,
                        release,Wrap(input.RigYaw+aligned),ride.Thunder,ride.EarlyReturn);
                }
            }
            else if(release*60>=StaffClock.ExitFrames)ride=default;
            else
            {
                float facing=seatHeading;
                if(ride.Exiting)facing+=Wrap(yaw-facing)*Ease((float)lifetime/Math.Max(.03f,StaffClock.ExitFrames/60f-ride.Release));
                staff=StaffClock.Sample(bank.Staff!,ride.Serial,ride.Side,ride.Age+lifetime,release,
                    Wrap(input.RigYaw+facing),ride.Bank*(1-Ease((float)lifetime/.34f)));
            }
        }
        return new(state,Change.Synchronize,(float)age,tree,warp,input,default,0,depth,
            options.Secondary,Cycle:cycle,Aerial:staff,GaitChange:matched);
    }
}
