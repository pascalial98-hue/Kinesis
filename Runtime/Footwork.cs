using static Kinesis.MotionMath;

namespace Kinesis;

// Positive distances point along the *incoming* heading. The two sides
// share the same root samples. Speeds and times here are in m/s and seconds.
internal readonly record struct TurnEnvelope(Gait Gait,bool Full)
{
    internal const float WalkRate=1.68f;
    internal bool Fast=>Gait==Gait.Sprint;
    internal bool Valid=>Gait is Gait.Sprint or Gait.Walk;
    internal float Speed=>Fast?7.8f:2.4f;
    // Full keyboard sprint reversals spend a real brake before the push.
    // The extra 120 ms belongs to a stop clip, not a slowed-down pivot.
    internal float Lead=>Fast && Full?Footwork.SprintSpan-.200f:0;
    private float Plant=>Fast?(Full?12:10)/60f:(Full?22:18)/(60*WalkRate);
    internal float Apex=>Plant+Lead;
    internal float ArcEnd=>Fast?SprintSweep.End:Plant+Ramp;
    internal float Ramp=>Fast?.52f:.128f;
    internal float End=>Apex+Ramp;
    internal float MaxLead=>Fast?Footwork.SprintDistance*Apex/Footwork.SprintSpan:
        Valid?.5f*Speed*Apex:0;
    internal float MaxTotal=>Fast?Footwork.SprintDistance:MaxLead;
    internal float IncomingGain(float intensity,float spent,float brakeSeconds)
    {
        if(!Valid)return 0;
        float room=Math.Max(0,MaxTotal*intensity-spent)/MaxLead;
        if(!Fast)return room;
        // Join the release brake at its current speed. No extra full
        // sprint step when the opposite key becomes exclusive.
        return Math.Min(room,intensity*Footwork.SprintRate(brakeSeconds));
    }
    private static float Hermite(float t,float end,float length,float v0,float v1)
    {
        float u=t/end;
        return u*(end*v0+u*((3*length-end*(2*v0+v1))+u*(end*(v0+v1)-2*length)));
    }
    internal float Incoming(float t,float slope=1.55f)
    {
        if(Fast)
        {
            float u=Unit(t/Apex);
            if(slope==1.55f)return MaxLead*Footwork.Cubic(u);
            // Enter a partial brake at its measured speed. Matching the
            // remaining length with Hermite is monotone through slope 3.
            // A nearly spent release needs a steeper initial decay.
            return MaxLead*(slope<=3
                ? u*(slope+u*(3-2*slope+u*(slope-2)))
                : 1-MathF.Pow(1-u,slope));
        }
        float x=Math.Clamp(t/Apex,0,1);
        return MaxLead*x*(2-x);
    }
    internal float Outgoing(float t)
    {
        if(!(t>Apex) || !Valid)return 0;
        float x=t-Apex;
        // Cubic sections through the original displacement from frame 10
        // to 22 and 34. Settle to FF's cruise velocity once the other foot
        // lands. The walk rolls off more slowly, with no standing interval.
        if(!Fast)return x<Ramp?Speed*.5f*x*x/Ramp:Speed*(x-.5f*Ramp);
        if(x<.2f)return Hermite(x,.2f,.70034f,0,5.405f);
        if(x<.4f)return .70034f+Hermite(x-.2f,.2f,1.30369f,5.405f,7.26f);
        float y=Math.Min(.12f,x-.4f);
        return 2.00403f+7.26f*y+(.5f*(Speed-7.26f)/.12f)*y*y+Speed*Math.Max(0,x-.52f);
    }
    internal float Signed(float t,float gain=1,float slope=1.55f)=>Incoming(t,slope)*gain-Outgoing(t);
    internal float ExitShare(float t)
    {
        if(t<=Apex)return 0;
        if(t>=End)return 1;
        const float half=.00075f;
        return Math.Clamp((Outgoing(t+half)-Outgoing(t-half))/(2*half*Speed),0,1);
    }
    internal static bool Opposite(StrideKey old,StrideKey next)=>
        (old==StrideKey.Forward && next==StrideKey.Back) || (old==StrideKey.Back && next==StrideKey.Forward) ||
        (old==StrideKey.Left && next==StrideKey.Right) || (old==StrideKey.Right && next==StrideKey.Left);
    internal float ArcShare(float seconds,float blend)
    {
        if(seconds<0 || seconds>=ArcEnd)return 1;
        if(Fast)return SprintSweep.Allowance(seconds,blend,Full);
        const float low=.18f;
        float cruise=seconds<Plant?1-Ease(seconds/Plant):ExitShare(seconds+Lead);
        return Unit(1-(1-low)*Unit(blend)*(1-cruise));
    }
}


// Constants and time maps from the calibrated 2.2 Peet release.
// These are upper bounds for a step, never authorizations for movement.
internal static class Footwork
{
    internal const float SprintDistance=1.18f, SprintSpan=.320f;
    // Both Rossi walk stops transfer support around frame 21. The root
    // settles at 47, well before the trailing foot closes at frame 59.
    // Fit travel to the retargeted sole path, not the source actor's size.
    internal const float WalkDistance=.90f, WalkSpan=47/60f;
    internal static float WalkSlide(float seconds)
    {
        float u=Unit(seconds/WalkSpan);
        return WalkDistance*u*(1+u*(1-u));
    }
    private static float WalkSpeed(float seconds)
    {
        float u=Unit(seconds/WalkSpan);
        return WalkDistance/WalkSpan*(1-u)*(1+3*u);
    }
    internal static float Cubic(float u)
    {
        float x=Unit(u);
        return x*(1.55f-.10f*x-.45f*x*x);
    }
    internal static float SprintRate(float seconds)
    {
        float x=Unit(seconds/SprintSpan);
        return Unit((1.55f-.20f*x-1.35f*x*x)/1.55f);
    }
    internal static float Slide(float t)=>SprintDistance*Cubic(t/SprintSpan);
    internal static float ChordFade(float t)=>1-Ease((t-.100f)/.105f);
    internal static float ContactTime(in Footfall step)
    {
        float t=step.Elapsed;
        float apex=step.Envelope.Apex;
        float v=step.Stop && step.Gait==Gait.Walk?WalkSpeed(t)*step.Gain:
            step.Stop?SprintDistance*1.55f/SprintSpan*SprintRate(t):
            t<apex?step.Envelope.Speed*(1-t/apex):-step.Envelope.Speed*step.Envelope.ExitShare(t);
        float error=step.Metres-step.Scheduled;
        float dt=error*v/(v*v+1.4f);
        return t+Math.Clamp(dt,-.026f,.012f)*Ease(t/.07f);
    }
    private static float Segment(float f, float x0,float y0,float v0, float x1,float y1,float v1)
    {
        float span=x1-x0, t=(f-x0)/span;
        return y0+(y1-y0)*Ease(t)+span*t*(1-t)*((1-t)*v0-t*v1);
    }
    internal static float SprintStop(float seconds)
    {
        float f=60*seconds;
        if(f>=40) return seconds;
        if(f<=4) return Segment(f,0,0,1.18f,4,4,.75f)/60;
        if(f<=15)return Segment(f,4,4,.75f,15,10.7f,.76f)/60;
        const float next=21;
        if(f<=25)return Segment(f,15,10.7f,.76f,25,next,1.24f)/60;
        return Segment(f,25,next,1.24f,40,40,1f)/60;
    }
}
internal enum Roll { None, Release, Chord, Keys, Arc }
internal readonly record struct Footfall(Roll Mode,Gait Gait,float Elapsed,float Metres,float Scheduled,
    float Prior,float Gain,bool Full,float Peak=0,float Asked=0,float Granted=0,float Native=0,float Slope=1.55f)
{
    internal bool Stop=>Mode==Roll.Release;
    internal bool Pivot=>Mode==Roll.Keys;
    internal bool Active=>Mode!=Roll.None;
    internal TurnEnvelope Envelope=>new(Gait,Full);
}
