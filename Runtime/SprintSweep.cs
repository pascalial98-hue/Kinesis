using static Kinesis.MotionMath;
namespace Kinesis;

// A sweep is a continuous change of travel with the same key down.
// Use the existing sprint pivot. Its sampled yaw and forward excursion
// both crest at frame ten. Slow the ground through that weight transfer,
// never the player input or the animation as a whole.
internal static class SprintSweep
{
    internal const float Load=.188f, Push=.254f, Turn=.213f;
    internal const float Recovery=.462f, End=Push+Recovery;
    internal const float YawRate=18.1f;

    // A flick can continue well beyond a half circle. The applied
    // orientation is rate-limited. Give both the pose and the outgoing
    // step that same extra time, then recover it in the running tail.
    internal static float Delay(float age,float dt,float extent,float prior)
    {
        if(age<=0 || age>=.75f)return 0;
        float extra=Math.Clamp((Math.Abs(extent)-167*Rad)/YawRate,0,.112f)*
            Ease((Math.Abs(extent)-175*Rad)/(11*Rad));
        float desired=extra*Ease((age-.043f)/(Load+extra-.043f))*
            (1-Ease((age-Push-extra)/.368f));
        return Math.Clamp(desired,Math.Max(0,prior-.45f*dt),prior+.56f*dt);
    }
    internal static float StopWeight(float depth)=>Ease((depth-.687f)/.29f);

    internal static float RotationStep(float dt,float clock,float ceiling,float remaining)
    {
        // The first and last few degrees should not move at the speed
        // of the crossing. Integrate a finite braking distance, including
        // the sample which crosses into the deceleration zone.
        if(clock>=Turn+.032f)return ceiling*dt;
        float u=Unit(clock/Turn);
        float v=ceiling*(.83f+.21f*4*u*(1-u));
        const float span=.057f;
        float brake=.5f*v*span;
        if(remaining>=brake+v*dt || clock<Turn*.47f)return v*dt;
        float coast=Math.Max(0,(remaining-brake)/v);
        float after=Math.Max(0,MathF.Sqrt(Unit(remaining/brake))-(dt-coast)/span);
        return Math.Max(0,remaining-brake*after*after);
    }

    internal static float Allowance(float t,float depth,bool full)
    {
        if(t<0 || t>=End)return 1;
        float w=StopWeight(depth);
        float floor=float.Lerp(.50f,full?0:.12f,w);
        // A mild change keeps rolling. A sharp reversal takes the load on
        // the pad and the pelvis continues past it, while the step is zero.
        float bend=Unit(t/Load);
        // Evaluate the remaining speed directly near zero, so a tiny
        // positive step does not disappear in a subtraction from one.
        float rolling=Ease((1-bend)*(1-(.42f+.30f*w)*bend));
        float release=Load+(Push-Load)*w;
        float u=Unit((t-release)/Recovery);
        float outgoing=u*(2-u);
        return Unit(floor+(1-floor)*(rolling+(1-rolling)*outgoing));
    }

    internal static float Time(float seconds,float end)
    {
        // Keep the pivot and support in the same sample. Enter with zero
        // angular velocity, then ease the small phase offset back into
        // the ordinary running tail without repeating the launch.
        if(seconds<Turn)
        {
            float u=seconds/Turn;
            return end*u*u*(1.875f-.875f*u+1.52f*(1-u)*(1-u));
        }
        const float span=.32f;
        float x=Unit((seconds-Turn)/span);
        return seconds+(end-Turn)*(1-Ease(x))+(1.125f*end/Turn-1)*span*x*(1-x)*(1-x);
    }
    internal static float Contact(float t)=>Ease((t-.025f)/.078f)*(1-Ease((t-Push)/.145f));
}
