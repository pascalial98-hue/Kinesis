using System.Numerics;
using static Kinesis.MotionMath;

namespace Kinesis;

// A one-shot laid over an ordinary stride. The game keeps its own movement,
// support clock and jump state, even while both feet leave the ground.
internal sealed class SkipLibrary
{
    internal readonly record struct Phrase(Clip Clip,float Entry,float Cycles);
    internal readonly Phrase Walk,Run;

    internal SkipLibrary(MotionBank bank)
    {
        using var stream=bank.Kit.Open("Skip.gz");
        using var reader=new BinaryReader(stream);
        if(!reader.ReadBytes(4).AsSpan().SequenceEqual("RS01"u8))throw new InvalidDataException("RS01");
        Phrase Read(string name,Gait gait,int frames)
        {
            var clip=new Clip(reader,bank.Joints.Length,ride:true);
            if(clip.Name!=name || clip.From!=gait || clip.To!=gait || clip.Frames!=frames ||
               clip.Waist.Any(v=>v.Y>1.44f))throw new InvalidDataException(name);
            // Source and host loops have different heel-strike origins. Match
            // the overlap on the retargeted legs, not the source frame index.
            var loop=bank.Cycle(gait);
            float period=gait.Period();
            float Match(bool end)
            {
                float best=float.PositiveInfinity,phase=0;
                for(int n=0;n<96;n++)
                {
                    float x=n/96f,score=0;
                    for(int i=2;i<15;i+=2)
                    {
                        float t=i/60f;
                        var a=clip.At(end?clip.Duration-t:t,Foot.Peet);
                        var b=loop.Phase(Frac(x+(end?-t:t)/period),Foot.Peet);
                        float d=4*Vector3.DistanceSquared(a.Local(1),b.Local(1));
                        for(int j=0;j<bank.Joints.Length;j++)
                        {
                            var joint=bank.Joints[j];
                            if(joint.Part!=Part.Leg)continue;
                            float cos=Quaternion.Dot(a.Rotation(j),b.Rotation(j));
                            d+=1-cos*cos;
                        }
                        score+=d*(1-Math.Abs(i-7.5f)/8);
                    }
                    if(score<best){best=score;phase=x;}
                }
                return phase;
            }
            float enter=Match(false),exit=Match(true);
            // Both special clips end on the first local step. A phase
            // picked only from the legs can leave a visible arm recoil.
            if(Math.Abs(PhaseError(enter,0))<.04f && Math.Abs(PhaseError(exit,0))<.04f)
                enter=exit=0;
            float beats=clip.Duration/period;
            float span=beats+PhaseError(exit,enter+beats);
            return new(clip,enter,span);
        }
        Walk=Read("walk_sp",Gait.Walk,206);
        Run=Read("run_sp",Gait.Run,221);
        if(stream.ReadByte()!=-1)throw new InvalidDataException("Extra skip data");
    }
}

// A snapshot can be advanced by the GPose clock without running another
// random draw, or advancing the live graph while the copy is paused.
internal readonly record struct SkipBlend(Take Take,float Release=0)
{
    internal const float Cancel=.17f;
    internal bool Active=>Take.Clip!=null;
    internal float Weight(float ahead=0)
    {
        if(Take.Clip==null)return 0;
        float t=Take.Seconds+Take.Rate*ahead;
        float tail=Take.Clip.From==Gait.Run?.365f:.285f;
        float mask=Ease(t/.25f)*Ease((Take.Clip.Duration-t)/tail);
        return Release>0?mask*(1-Ease((Release+ahead)/Cancel)):mask;
    }
    internal SkipBlend Advance(float dt,bool cancel=false)
    {
        if(Take.Clip==null || dt<=0)return this;
        float t=Take.Seconds+dt*Take.Rate;
        float release=cancel || Release>0?Release+dt:0;
        if(t>=Take.Clip.Duration || release>=Cancel)return default;
        return new(Take with {Seconds=t},release);
    }
}

internal sealed class SkipClock(SkipLibrary library,Random? dice=null)
{
    // One lottery per eligible window, not per frame. Both gaits share
    // a rest interval, including when a phrase was cut short.
    internal const float Cooldown=12f;
    private const float Warmup=2.1f,Retry=2.25f;
    private SkipBlend current;
    private float stable,retry,cooldown,priorPhase,offCourse;
    private int serial;
    internal void Clear()
    {
        current=default;
        stable=retry=cooldown=priorPhase=offCourse=0;
        serial=0;
    }
    internal SkipBlend Tick(in AnimationFrame f,in Settings opt)
    {
        if(!f.Active){Clear();return default;}
        var state=f.State;
        var gait=state.Gait;
        var input=f.Input;
        float dt=input.Dt;
        cooldown=Math.Max(0,cooldown-dt);
        bool loop=state is {Node:Node.Stride,Gait:Gait.Walk or Gait.Run,Mode:PivotMode.None};
        if(serial!=state.Serial || !loop)
        {
            // A graph edge already starts an inertial handoff from the last
            // visible pose. A second fade would compete with the new action.
            if(current.Active)cooldown=Cooldown;
            serial=state.Serial;stable=retry=0;current=default;
            priorPhase=f.Tree.Basis.Phase;
            return default;
        }
        var m=f.Motion;
        bool straight=opt.SkipEnabled && opt.Transitions && (opt.Profile??MotionProfile.Authored)==MotionProfile.Authored &&
            input.Binding.Gait==gait && !input.Binding.NativeLead && input.Binding.Strafe==0 &&
            !input.Binding.Paw && !input.Travel.Active && !input.Jump.Known &&
            !f.GaitChange && !m.Reverse && !input.LateralInput && !input.Input.Chord() &&
            Math.Abs(m.Slope)<.20f && Math.Abs(m.TurnRate)<1.1f && MathF.Cos(m.Heading-input.RigYaw)>.87f &&
            m.Smoothed>gait.Nominal()*.74f && f.Tree.Sources.Lateral<.04f;
        // Allow a single coalesced position sample without treating it as a stop.
        straight&=m.Moving || m.StillFor<.045f && (input.Input.Single() || input.AutoRun);
        var phrase=gait==Gait.Walk?library.Walk:library.Run;
        var basis=f.Tree.Basis;
        float progress=PhaseError(basis.Phase,priorPhase);
        float past=PhaseError(basis.Phase,phrase.Entry);
        priorPhase=basis.Phase;
        float rate=Math.Clamp(basis.Rate*gait.Period(),.84f,1.28f)
            *phrase.Clip.Duration/(gait.Period()*phrase.Cycles);
        if(current.Active)
        {
            // Enter on a straight stride. Keep the phrase through camera
            // drags, even when the measured yaw rate spikes for a frame.
            // Actual pivot, jump, stop and gait edges already exited above.
            bool cancel=!opt.SkipEnabled || !opt.Transitions || input.Travel.Active ||
                input.Jump.Known || input.Binding.Paw || input.LateralInput ||
                Math.Abs(input.Binding.Strafe)>.15f || f.Tree.Sources.Lateral>.12f ||
                (opt.Profile??MotionProfile.Authored)!=MotionProfile.Authored;
            bool lost=Math.Abs(m.Slope)>.29f || m.Smoothed<gait.Nominal()*.50f ||
                m.StillFor>.065f || MathF.Cos(m.Heading-input.RigYaw)<.48f;
            offCourse=lost?offCourse+dt:0;
            current=current with {Take=current.Take with {Rate=rate}};
            current=current.Advance(dt,cancel || offCourse>.115f);
            if(!current.Active)cooldown=Cooldown;
            return current;
        }
        if(!straight){stable=retry=0;return default;}
        stable+=dt;
        retry=Math.Max(0,retry-dt);
        if(stable<Warmup || retry>0 || cooldown>0 || past<0 || past>=progress || progress>.26f)
            return default;
        retry=Retry;
        if((dice??Random.Shared).NextSingle()>=(gait==Gait.Walk?.42f:.35f))return default;
        float time=dt*rate*past/progress;
        offCourse=0;current=new(new(phrase.Clip,time,rate));
        stable=0;
        return current;
    }
}
