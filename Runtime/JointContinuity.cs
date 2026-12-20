using System.Numerics;
using static Kinesis.MotionMath;

namespace Kinesis;

// Measured in the same visual, pre-IK local frame on every tick. No
// native facing, terrain offset or secondary spring is integrated twice.
internal static class JointContinuity
{
    internal static Vector3 Slope(Vector3 v,Vector3 earlier,float dt,float lastDt)
    {
        // An isolated spike is a poor estimate of the outgoing motion.
        // Follow a real reversal immediately instead of averaging across it.
        if(Vector3.Dot(v,earlier)<=0 || lastDt<.001f || lastDt>.05f)return v;
        return Vector3.Lerp(v,earlier,Math.Clamp(.36f*dt/(dt+lastDt),.04f,.28f));
    }

    internal static bool Limb(int i)=>i is 5 or 6 or 18 or 19 or 29 or 30 or 44 or 45 or 52 or 53;
    internal static bool Left(int i)=>i is 5 or 18 or 29 or 44 or 52;
    internal static float Load(int i,in LegDescriptor pose)
    {
        if(!pose.Usable || !Limb(i))return 0;
        return LegDescriptor.Contact(Left(i)?pose.LeftHeight:pose.RightHeight);
    }

    // The stored pose is one rendered tick in the past. Move it up to
    // this tick, limiting travel as the next footfall gets closer. Do not
    // extrapolate over pauses, hierarchy replacement or a re-acquisition.
    internal static float Advance(in Joint b,float dt,float load,bool hop,bool pivot)
    {
        float t=MathF.Min(dt,.021f)*(1-Ease((dt-.028f)/.035f));
        if(b.Part==Part.Leg)
        {
            if(hop)return .06f*t;
            return t*(pivot?.43f:.80f)*(1-.34f*load);
        }
        return t*(b.Part==Part.Core?.88f:.83f);
    }

    internal static float Span(in Joint b,float original,float error,float speed,float load,
        bool finishing,bool turn,bool quick)
    {
        // Large pose corrections need enough time to finish. No delay is
        // added to the clip, the underlying gait, input or the event clock.
        float amount=Ease(.82f*error+.032f*speed);
        float w=original;
        if(finishing)w=Math.Min(w,.063f+.04f*amount);
        if(b.Part==Part.Leg)
        {
            if(turn)return original*1.015f;
            if(Limb(b.Index))return w*(1.01f+.12f*amount-.11f*load);
            if(b.Index is 1 or 3)return w*(1+.065f*amount);
            return w*(1.08f+.18f*amount);
        }
        float scale=b.Index switch
        {
            33 or 46=>.99f+.12f*amount,
            4 or 11 or 22=>1.04f+.17f*amount,
            34 or 35=>1.11f+.18f*amount,
            47 or 48=>1.13f+.21f*amount,
            59 or 60=>1.19f+.22f*amount,
            64 or 65 or >=70 and <100=>1.24f+.24f*amount,
            _=>b.Part switch
            {
                Part.Hair=>1.33f+.26f*amount, Part.Ears=>1.16f+.15f*amount,
                Part.Tail=>1.41f+.33f*amount, _=>1.04f
            }
        };
        if(quick)scale=1+(scale-1)*.66f;
        return Math.Min(w*scale,b.Part==Part.Core?.228f:.325f);
    }
}
