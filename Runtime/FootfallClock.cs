using static Kinesis.MotionMath;
namespace Kinesis;

// Read only the normalized playback time already associated with the
// footstep events. Motion speed is not a second clock. Output is cycles/s.
internal sealed class FootfallClock
{
    private bool ready,lead,loopStart;
    private float prior,filtered,stale,interval;
    internal void Reset(){ready=lead=loopStart=false;stale=0;}
    internal float Cadence=>filtered;
    internal bool Tracking=>ready;

    // A run start ends at loop time zero. Count its remaining source
    // seconds backwards in units of the destination loop. Both clips use
    // the same native playback multiplier, including movement buffs.
    internal static bool TryForward(in Playback b,out float target)
    {
        target=0;
        if(b.Paw || b.Strafe!=0 || b.Gait==Gait.Idle)return false;
        if(!b.NativeLead){target=Target(b);return true;}
        if(b.Gait!=Gait.Run || b.Length is not (>.4f and <1.3f))return false;
        float length=b.LoopLength is >.5f and <.9f?b.LoopLength:Gait.Run.Period();
        target=Target(b with {Phase=(b.Phase-1)*b.Length/length,NativeLead=false,Length=length});
        return true;
    }

    // C042 events from the two move_a timelines and the stock move_b
    // side loops. Phase offsets are measured on the fitted Peet pads.
    internal static float Target(in Playback b)
    {
        if(b.Strafe!=0)
            return Frac(b.SidePhase-7/30f+25/80f+(b.Strafe>0?.5f:0));
        bool stock=b.Gait==Gait.Walk?Math.Abs(b.Length-1)<.004f:
            Math.Abs(b.Length-20/30f)<.004f;
        return Frac(b.Phase+(b.Gait switch
        {
            Gait.Walk=>19/64f-(stock?9/30f:10/32f),
            Gait.Run=>16/40f-7/20f,
            // Nonuniform event spacing. Match the midpoint of each
            // pair so the two half-strides keep equal lengths.
            Gait.Sprint=>15/42f-(stock?.425f:7.75f/21f),
            _=>0
        }));
    }

    // The side loop has no launch clip and keeps its own phase search.
    internal float Advance(float phase,float target,float nominal,float dt)=>
        Measure(target,nominal,dt,false)?Follow(phase,target,dt,0):filtered;

    internal float Forward(in Playback sample,float phase,float target,float previous,float dt,
        bool canSeed,float protection,out bool seed,float initialScale=1)
    {
        if(sample.NativeLead && !lead)Reset();
        seed=canSeed && !ready;
        if(sample.NativeLead)
            interval=ready?interval+(dt-interval)*Damp(dt,.10f):dt;
        bool boundary=sample.NativeLead?sample.Phase>=1:lead || loopStart;
        loopStart=lead && !sample.NativeLead && sample.Phase==0;
        lead=sample.NativeLead;
        bool start=!ready;
        bool fresh=Measure(target,1/sample.Gait.Period(),dt,boundary);
        if(start)filtered*=initialScale;
        if(seed)return filtered;
        // Loop zero follows the clamped endpoint by one callback. If a
        // callback spans multiple 60 Hz source frames, account for the
        // mean excess delay until the endpoint is actually observed.
        float ahead=lead?interval:0;
        if(lead && sample.Phase<1)ahead+=.5f*Math.Max(0,interval-1f/60);
        float next=fresh?Follow(phase,target-filtered*ahead,dt,protection):filtered;
        // A long callback is often followed by a short one. Smooth the
        // correction well below a step interval, including after handoff.
        return previous+(next-previous)*Damp(dt,.026f+.012f*protection);
    }

    private bool Measure(float target,float nominal,float dt,bool boundary)
    {
        float d=PhaseError(target,prior);
        prior=target;
        if(!ready)
        {
            ready=true;
            filtered=nominal;
            stale=0;
        }
        else if(boundary)
        {
            // A clamped lead endpoint and the loop's first sample can
            // both report the same instant. Neither measures playback speed.
            stale=0;
        }
        else if(d>.00001f && d<Math.Min(.47f,nominal*(dt+.015f)*1.85f))
        {
            // Local time and the framework callback can be one tick apart.
            // Average their differences instead of replaying tick jitter.
            float measured=Math.Clamp(d/(dt+stale),nominal*.40f,nominal*1.90f);
            filtered+=(measured-filtered)*Damp(dt+stale,.088f);
            stale=0;
        }
        else
        {
            stale+=dt;
            if(stale>.075f)filtered+=(nominal-filtered)*Damp(dt,.13f);
            return false;
        }
        return true;
    }

    private float Follow(float phase,float target,float dt,float protection)
    {
        // Reacquire gradually after an authored transfer, phase search
        // or sample wrap. Never rewind the legs or jump to another frame.
        float error=PhaseError(target,phase+filtered*dt);
        // Stay within 5% of the observed cadence during the first steps,
        // then restore the steady-state response and its 24% limit.
        float limit=filtered*(.24f-.19f*protection);
        float bias=Math.Clamp(error*Damp(dt,.052f+.13f*protection)/dt,-limit,limit);
        return filtered+bias;
    }
}
