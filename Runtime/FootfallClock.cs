using static Kinesis.MotionMath;
namespace Kinesis;

// Read only the normalized playback time already associated with the
// footstep events. Motion speed is not a second clock. Output is cycles/s.
internal sealed class FootfallClock
{
    private bool ready;
    private float prior,filtered,stale;
    internal void Reset(){ready=false;stale=0;}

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

    internal float Advance(float phase,float target,float nominal,float dt)
    {
        float d=PhaseError(target,prior);
        prior=target;
        if(!ready)
        {
            ready=true;
            filtered=nominal;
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
            return filtered;
        }
        // Reacquire gradually after an authored transfer, phase search
        // or sample wrap. Never rewind the legs or jump to another frame.
        float error=PhaseError(target,phase+filtered*dt);
        float bias=Math.Clamp(error*Damp(dt,.052f)/dt,-filtered*.24f,filtered*.24f);
        return filtered+bias;
    }
}
