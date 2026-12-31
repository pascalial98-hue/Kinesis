using System.Numerics;
using static Kinesis.MotionMath;

namespace Kinesis;

// The two halves of an ordinary game step. The first may retain a recent
// manual axis, the second can ONLY reduce the allowance the host returned.
// No timer, autonomous input source, world-space output or queued distance.
internal readonly record struct GroundTick(uint Index,double Now,float Dt,Vector2 At,float Yaw,
    StrideKey Key,Vector2 Raw,bool Pressed=false)
{
    internal bool Valid=>double.IsFinite(Now) && float.IsFinite(At.LengthSquared()+Yaw+Raw.LengthSquared())
        && Dt is >=.00035f and <=.0834f && Key.GroundKey();
    internal bool Manual=>Key.Single() && Raw.LengthSquared() is >=.5f and <1.15f;
}
internal readonly record struct DriveOptions(bool Enabled,bool Turns,bool Camera,bool Full,float Gain,bool SoftDash=false,
    bool WalkStop=false)
{
    internal bool Ready=>Enabled && Gain is >0 and <=1;
    internal static DriveOptions Normal=>new(true,true,true,true,1);
}
internal readonly record struct GroundOffer(Roll Mode,Vector2 Axis,float Metres)
{
    internal bool Retain=>Mode!=Roll.None && Axis!=Vector2.Zero;
}
internal enum EndStep { None, Complete, Interrupted, Blocked, Drift, Timeout, Unconfirmed, Disengaged }
internal readonly record struct DriveResult(int Serial,Footfall Travel,EndStep Reason,int Frames,int Reduced,
    float First,float Middle,float Last,float MaxSpeed);

internal sealed class StrideDrive
{
    private Gait candidate,gait,qualifying;
    private StrideKey qualifyingKey;
    private float travelled,held;
    private StrideKey approach,key;
    private Vector2 manual,origin,course;
    private float yaw,incoming,seconds,gain,prior,scheduled,peak,along,side,missing,slope;
    private double readyAt,manualAt,started,lastGraph;
    private bool armed,witnessed,confirmed,full,seen,issued,answered,manualSample,lineHeld,neutralGap;
    private bool transverse,walkStopReady;
    private bool WalkBrake=>mode==Roll.Release && gait==Gait.Walk;
    private bool Exiting=>mode==Roll.Keys && !transverse && gait==Gait.Sprint && confirmed &&
        seconds>=Path.End-.080f && sample.Manual && sample.Key==key && issued && answered &&
        granted>0 && !offer.Retain && along<-.85f && Math.Abs(Wrap(sample.Yaw-yaw-MathF.PI))<4*Rad;
    private uint tick,witness;
    private Roll mode;
    private GroundOffer offer;
    private GroundTick sample;
    private float asked,granted,native,maxSpeed,first,middle,last;
    private int frames,reduced;
    // Zero is a valid allowance through a planted sprint turn.
    private bool arcActive;
    private SprintOnset onset;
    private float launchShare=1;
    private float arcShare;
    private TurnEnvelope Path=>new(gait,full);
    private bool Driving=>mode is Roll.Release or Roll.Chord or Roll.Keys;
    private static bool Aligned(float a,float b)=>Math.Abs(Wrap(a-b))<=1.5f*Rad;
    internal DriveResult Last {get;private set;}
    internal bool Engaged=>Driving || armed || candidate!=Gait.Idle || arcActive || onset.Active;
    internal bool Active=>Driving;
    // Preserve a neutral gap only for an already observed A/D approach.
    // Any mixed, unknown or cross-axis sample releases the old receipt.
    internal bool Accepts(StrideKey input,bool strafe)=>
        input.GroundKey() && (!strafe || input.SideKey() || input==StrideKey.SideBoth ||
            input==StrideKey.None && approach.SideKey());
    internal Roll Kind=>mode;
    internal float Elapsed=>seconds;
    internal bool Pending(uint index)=>seen && tick==index && (issued || manualSample);

    // A graph sample qualifies the current approach, never a previous actor.
    // An exclusive opposite key and a matching graph edge are both required
    // for a continuing pivot. Either callback may arrive first in the frame.
    internal void Observe(in AnimationFrame f,in DriveOptions opt,double now)
    {
        bool allowWalkStop=opt.WalkStop && !f.Input.Jump.Known && f.Input.Binding.Strafe==0 &&
            f.Input.Binding.Gait is Gait.Walk or Gait.Idle;
        if(!opt.Ready || !f.Active || f.Input.AutoRun || !f.Input.Valid || f.Input.Binding.Paw || !Accepts(f.Input.Input,f.Input.Binding.Strafe!=0) ||
           WalkBrake && !allowWalkStop ||
           f.Cause==Change.Demo || !double.IsFinite(now))
        { Reset();return; }
        lastGraph=now;
        if(!allowWalkStop)walkStopReady=false;
        onset.Observe(f,opt.SoftDash && !Driving && !arcActive,now);
        var k=f.State;var input=f.Input.Input;
        bool lateral=f.Motion.SideGait!=Gait.Idle;
        var movingGait=lateral?f.Motion.SideGait:k.Gait;
        bool walk=movingGait==Gait.Walk && opt.Turns;
        // Accumulate actual uninterrupted travel, including the final
        // straight strides of a turn-start or the measured outgoing push.
        // A retained incoming axis must never arm itself. Issuing another
        // step still requires a fresh, matching, *manual* ground receipt.
        bool pushing=mode==Roll.Keys && input==key && seconds>Path.Apex &&
            Vector2.Dot(f.Motion.Delta,course)<-.91f*f.Motion.Distance;
        bool straight=k.Moving && (movingGait==Gait.Sprint || walk) && f.Motion.Speed>1.1f &&
            (lateral ? opt.Turns && !Driving && !k.Turning && !f.Motion.Reverse :
                f.Input.Binding.Gait==k.Gait && f.Input.Binding.Strafe==0 && input.Single() &&
                (pushing || !Driving && MathF.Cos(f.Motion.Heading-f.Input.Facing)>.96f));
        if(!straight || movingGait!=qualifying || input!=qualifyingKey || candidate!=Gait.Idle && lateral!=transverse)
        {held=travelled=0;qualifying=movingGait;qualifyingKey=input;}
        if(straight)
        {
            held=Math.Min(1,held+f.Input.Dt);
            travelled=Math.Min(3,travelled+f.Motion.Distance);
        }
        if(Driving)
        {
            bool match=mode switch
            {
                Roll.Keys=>opt.Turns && k.Mode==PivotMode.Keys && k.Gait==gait && input==key,
                Roll.Release=>k.Node==Node.Brake && k.Gait==gait && input==StrideKey.None,
                _=>k.Moving && k.Gait==gait && input==approach.Pair()
            };
            if(match)confirmed=true;
            else if(input!=key && Exiting)return;
            // A release can become a pivot before or after this observation.
            else if(!((mode is Roll.Release or Roll.Chord) && TurnEnvelope.Opposite(approach,input)
                && opt.Turns && seconds<.212f) && (confirmed || now-started>.09))
            { Finish(EndStep.Disengaged);return; }
            return;
        }
        arcActive=false;arcShare=0;
        if(opt.Turns && opt.Camera && input.Single() && !lateral && f.Input.Binding.Strafe==0)
        {
            var arc=new TurnEnvelope(k.Gait,opt.Full);
            if(k.Mode==PivotMode.Curve && arc.Valid && f.ArcClock<arc.ArcEnd)
            {
                arcActive=true;
                arcShare=arc.ArcShare(f.ArcClock,f.Depth);
                key=input;gait=k.Gait;seconds=f.ArcClock;full=opt.Full;
            }
        }
        if(arcActive)
        { held=travelled=0;Disarm();return; }
        bool cruise=straight && held>=(walk?.16f:.26f) && travelled>=(walk?.20f:.85f);
        if(cruise)
        {
            if(candidate!=movingGait || approach!=input || lateral!=transverse)Disarm();
            candidate=movingGait;approach=input;readyAt=now;transverse=lateral;
            walkStopReady=allowWalkStop && walk && !lateral && k.Node is Node.Start or Node.Stride;
            if(lateral)incoming=f.Motion.Heading;
        }
        else if(candidate!=Gait.Idle)
        {
            // Leave one edge for the ground callback, including a short
            // neutral gap on a walking turn, but not a change of gait.
            if(transverse)
            {
                if(!opt.Turns || now-readyAt>SideApproach.Gap ||
                   !(input is StrideKey.None or StrideKey.SideBoth ||
                     TurnEnvelope.Opposite(approach,input) && k.Mode==PivotMode.Keys && k.Gait==candidate))
                    Disarm();
            }
            else if(input==approach || input.Single() && input.SideKey()!=approach.SideKey() ||
               input.Chord() && input!=approach.Pair() || f.Input.Binding.Gait==Gait.Run ||
               now-readyAt>(candidate==Gait.Walk?.175:.105))Disarm();
        }
    }

    private void Disarm()
    {
        armed=witnessed=manualSample=neutralGap=transverse=walkStopReady=false;
        candidate=Gait.Idle;approach=StrideKey.None;
    }
    internal void Reset()
    {
        if(Driving)Finish(EndStep.Disengaged);
        held=travelled=0;qualifying=Gait.Idle;qualifyingKey=StrideKey.None;
        Disarm();seen=issued=answered=false;mode=Roll.None;arcActive=false;arcShare=0;
        offer=default;onset=default;launchShare=1;
    }
    private Footfall Status(float z)=>new(mode,gait,seconds,z,scheduled,prior,gain,full,
        Math.Max(peak,z),asked,granted,native,slope);
    internal Footfall Read(Vector2 at,StrideKey input)
    {
        if(!float.IsFinite(at.LengthSquared()))return default;
        if(mode==Roll.Arc && arcActive && input==key)return new(mode,gait,seconds,0,0,0,1,full,0,asked,granted,native);
        if(!Driving || input!=key)return default;
        float z=Vector2.Dot(at-origin,course);
        return Math.Abs(z-along)>.72f?default:Status(z);
    }
    private GroundOffer Finish(EndStep reason)
    {
        if(reason!=EndStep.Complete)held=travelled=0;
        if(Driving)Last=new(Last.Serial+1,Status(along),reason,frames,reduced,first,middle,last,maxSpeed);
        Disarm();mode=Roll.None;arcActive=false;arcShare=0;issued=answered=false;
        onset=default;launchShare=1;
        return offer=default;
    }

    private void Begin(Roll next,in GroundTick f,in DriveOptions opt)
    {
        float gap=Driving?seconds:0;
        float spent=Driving?Math.Max(0,along):0;
        bool chord=mode==Roll.Chord;
        if(!Driving){gait=candidate;full=opt.Full;prior=0;yaw=f.Yaw;}
        held=travelled=0;
        mode=next;key=f.Key;started=f.Now;origin=f.At;course=Axis(transverse?incoming:yaw);
        gain=opt.Gain;slope=1.55f;confirmed=issued=answered=armed=false;
        if(next==Roll.Keys)
        {
            prior=spent;
            gain=Math.Min(opt.Gain,Path.IncomingGain(opt.Gain,spent,gap));
            float rate=opt.Gain*Footwork.SprintRate(gap)*(chord?Footwork.ChordFade(gap):1);
            if(Path.Fast)
            {
                gain=Math.Min(gain,rate);
                if(gain>.0001f && spent>0)
                    slope=Math.Clamp(1.55f*rate/gain,1.55f,5);
            }
            if(spent<.002f && gap>.048f)gain=0;
        }
        along=side=seconds=scheduled=missing=peak=0;
        asked=granted=native=maxSpeed=first=middle=last=0;
        frames=reduced=0;
    }

    // Read what actually happened, including collision and any smaller step
    // granted by the host. Shortfall is discarded, never a future credit.
    private EndStep Measure(in GroundTick f)
    {
        var d=f.At-origin;
        float z=Vector2.Dot(d,course),lateral=d.X*course.Y-d.Y*course.X;
        float dz=z-along,dx=lateral-side;
        if(!float.IsFinite(z+lateral) || Math.Abs(dz)>.71f)return EndStep.Drift;
        lineHeld=false;
        if(offer.Retain)
        {
            lineHeld=dz>.0001f && Math.Abs(dx)<.003f+.04f*dz;
            if(!answered)return EndStep.Unconfirmed;
            if(dz<-.005f || dz>granted+Math.Max(.009f,.17f*granted) ||
               Math.Abs(dx)>.007f+.07f*Math.Max(0,dz))return EndStep.Drift;
            missing=asked>.002f && dz<.0003f?missing+sample.Dt:0;
            if(missing>=.045f || scheduled-z>.11f)return EndStep.Blocked;
        }
        static float SampleAt(float t,float s,float dt,float a,float b,float old)=>
            s>=t && s-dt<t+.000001f ? a+(b-a)*Unit((t-s+dt)/dt) : old;
        first=SampleAt(.08f,seconds,sample.Dt,along,z,first);
        middle=SampleAt(.16f,seconds,sample.Dt,along,z,middle);
        last=SampleAt(.24f,seconds,sample.Dt,along,z,last);
        along=z;side=lateral;peak=Math.Max(peak,z);
        return EndStep.None;
    }

    internal GroundOffer Step(in GroundTick f,in DriveOptions opt)
    {
        if(!opt.Ready || !f.Valid || f.Now-lastGraph is <0 or >.115 || WalkBrake && !opt.WalkStop)
        {Reset();return default;}
        if(seen && tick==f.Index)
        {
            // Repeat queries share an allowance. Changed input wins even
            // if the engine issues two foreground reads in one frame.
            if(sample.Key==f.Key && sample.Raw==f.Raw && sample.Pressed==f.Pressed &&
                Aligned(sample.Yaw,f.Yaw))return offer;
            return Finish(EndStep.Interrupted);
        }
        if(Driving)
        {
            if(unchecked(f.Index-tick)>2 || f.Now-sample.Now is <0 or >.095 ||
               Math.Abs(f.Now-started-seconds)>.107 || !confirmed && f.Now-started>.09)
                return Finish(EndStep.Timeout);
            var end=Measure(f);
            if(end!=EndStep.None)return Finish(end);
            if(Exiting && f.Key!=key)
            {
                // A late interruption may use the already confirmed,
                // unmodified manual stride at the end of the push. Never
                // use a retained forward signal as a new approach.
                var old=sample;
                Finish(EndStep.Complete);
                armed=witnessed=true;witness=old.Index;
                approach=old.Key;candidate=Gait.Sprint;readyAt=manualAt=old.Now;
                manual=old.Raw/Math.Max(1,old.Raw.Length());yaw=old.Yaw;
            }
        }
        seen=true;tick=f.Index;sample=f;manualSample=false;
        issued=answered=false;offer=default;launchShare=1;
        if(!Driving)
        {
            mode=Roll.None;
            if(onset.Active && !arcActive && candidate==Gait.Idle)
            {
                launchShare=onset.Allowance(f,opt.SoftDash);
                if(launchShare<1)
                {
                    // Only bound the host's own step. No axis is returned,
                    // and the pose graph continues to see normal movement.
                    issued=true;native=granted=asked=0;
                    return default;
                }
            }
            if(arcActive && opt.Camera && opt.Turns && f.Manual && f.Key==key)
            {
                mode=Roll.Arc;issued=true;native=granted=asked=0;
                return offer=new(mode,default,0);
            }
            if(arcActive){arcActive=false;arcShare=0;}
            if(candidate==Gait.Idle)return default;
            if(f.Manual && f.Key==approach)
            {
                if(f.Now-readyAt is <0 or >.105){Disarm();return default;}
                manual=f.Raw/Math.Max(1,f.Raw.Length());manualAt=f.Now;yaw=f.Yaw;
                neutralGap=false;armed=manualSample=true;return default;
            }
            bool walk=candidate==Gait.Walk;
            bool lateral=transverse;
            bool edge=armed && witnessed && f.Now>=manualAt && f.Now-manualAt<=(lateral?SideApproach.Gap:walk?.174:.09) &&
                f.Now-readyAt<=(lateral?SideApproach.Gap:walk?.175:.105) && Aligned(f.Yaw,yaw);
            if(!edge){Disarm();return default;}
            // Only an immediate release of the witnessed straight walk can
            // take the closing step. A chord, strafe or old gap never can.
            bool closing=walk && !lateral && walkStopReady && opt.WalkStop && !neutralGap &&
                f.Key==StrideKey.None && !f.Pressed && f.Raw==Vector2.Zero &&
                f.Now-manualAt<=.09 && f.Now-readyAt<=.105;
            if(!closing && (walk || lateral) && opt.Turns && (f.Key==StrideKey.None ||
               f.Key==approach.Pair()) && f.Raw==Vector2.Zero)
            {
                if((!neutralGap && unchecked(f.Index-witness)>2) || (f.Pressed && f.Key==StrideKey.None))
                    return Finish(EndStep.Interrupted);
                neutralGap=true;return default;
            }
            bool opposite=opt.Turns && TurnEnvelope.Opposite(approach,f.Key);
            if((unchecked(f.Index-witness)>2 && !neutralGap) || ((walk || lateral) && !opposite && !closing))
                return Finish(EndStep.Unconfirmed);
            if(opposite && Reversed(f))
            {
                Begin(Roll.Keys,f,opt);
                // Never restart a stopped approach after a neutral gap.
                if(neutralGap)gain=0;
                neutralGap=false;
            }
            else if(closing || !lateral && !walk && f.Key==StrideKey.None && !f.Pressed && f.Raw==Vector2.Zero)Begin(Roll.Release,f,opt);
            else if(!lateral && !walk && opt.Turns && f.Key==approach.Pair() && f.Raw==Vector2.Zero)Begin(Roll.Chord,f,opt);
            else return Finish(EndStep.Interrupted);
        }
        else if(mode is Roll.Release or Roll.Chord && opt.Turns && TurnEnvelope.Opposite(approach,f.Key) &&
            Reversed(f) && seconds<(mode==Roll.Chord?.211f:.175f) && Aligned(f.Yaw,yaw))
        {
            // Joining a release keeps its reduced velocity AND uses the
            // distance already travelled. A chord never grants a new pulse.
            Begin(Roll.Keys,f,opt);
            if(gait==Gait.Walk)gain=0;
        }
        else if(key!=f.Key || f.Pressed || mode!=Roll.Release && !opt.Turns ||
            mode==Roll.Keys && !Reversed(f) ||
            mode!=Roll.Keys && (f.Raw!=Vector2.Zero || !Aligned(f.Yaw,yaw)))
            return Finish(EndStep.Interrupted);

        float a=seconds,b=a+f.Dt;
        float cap=Path.Speed*f.Dt;
        float signed;
        if(mode==Roll.Keys)
        {
            var path=Path;
            if(a>=path.End)return Finish(EndStep.Complete);
            signed=path.Signed(b,gain,slope)-path.Signed(a,gain,slope);
            if(signed>0)
            {
                // Some rigs begin their own yaw before the old axis is
                // released. Tolerate only a small turn on a measured line.
                if(!Aligned(f.Yaw,yaw) && !(a>0 && lineHeld && Math.Abs(Wrap(f.Yaw-yaw))<6*Rad))
                    return Finish(EndStep.Interrupted);
                signed=Math.Min(signed,Math.Max(0,path.MaxLead*gain-Math.Max(along,scheduled)));
            }
        }
        else if(WalkBrake)
        {
            if(a>=Footwork.WalkSpan)return Finish(EndStep.Complete);
            float left=Footwork.WalkDistance*gain-Math.Max(along,scheduled);
            signed=Math.Min(left,(Footwork.WalkSlide(b)-Footwork.WalkSlide(a))*gain);
            if(signed<.00001f)return Finish(EndStep.Complete);
        }
        else
        {
            if(a>=Footwork.SprintSpan || mode==Roll.Chord && a>=.205f)
                return Finish(EndStep.Complete);
            float fade=mode==Roll.Chord?Footwork.ChordFade((a+b)*.5f):1;
            float left=Footwork.SprintDistance*gain-Math.Max(along,scheduled);
            signed=Math.Min(left,(Footwork.Slide(b)-Footwork.Slide(a))*fade*gain);
            if(signed<.00001f)return Finish(EndStep.Complete);
        }
        // A straddling frame uses only the net displacement. Outgoing
        // input is the newly selected original axis, never a fabricated one.
        seconds=b;
        asked=Math.Min(cap,Math.Abs(signed));native=granted=0;
        if(signed>0)asked=Math.Min(asked,cap*manual.Length());
        scheduled+=MathF.CopySign(asked,signed);
        Vector2 axis=signed>.00001f?Vector2.Normalize(manual)*(asked/cap):default;
        issued=true;
        return offer=new(mode,axis,asked);
    }

    private bool Reversed(in GroundTick f)=>f.Manual &&
        Vector2.Dot(Vector2.Normalize(f.Raw),Vector2.Normalize(manual))<-.994f;

    internal float Limit(uint index,float allowance)
    {
        if(!Pending(index) || !(allowance>=0 && float.IsFinite(allowance)))return allowance;
        if(manualSample)
        {
            if(allowance is >0 and <.75f)
            {witnessed=true;witness=index;}
            return allowance;
        }
        if(!issued)return allowance;
        if(!answered)
        {
            answered=true;frames++;
            native=allowance;
            if(mode==Roll.Arc)asked=allowance*arcShare;
            else if(launchShare<1)asked=allowance*launchShare;
            if(asked<allowance)reduced++;
        }
        float max=Math.Max(0,Math.Min(native,asked)-granted);
        float amount=Math.Min(allowance,max);
        granted+=amount;
        maxSpeed=Math.Max(maxSpeed,granted/sample.Dt);
        return amount;
    }
}
