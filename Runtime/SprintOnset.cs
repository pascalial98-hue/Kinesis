using System.Numerics;
using static Kinesis.MotionMath;
namespace Kinesis;

// One optional, strictly subtractive window per launch from a settled
// stand. No inverse speed, distance debt, held axis, or synthetic step.
internal struct SprintOnset
{
    internal const float Duration=.10f;
    private StrideKey key;
    private float rest,elapsed,yaw;
    private double began;
    private Vector2 direction;
    internal readonly bool Active=>key!=StrideKey.None;

    internal void Observe(in AnimationFrame f,bool enabled,double now)
    {
        if(!enabled || f.Input.Jump.Known || f.Input.Travel.Active || f.State.Group==Branch.Jump)
        {this=default;return;}
        bool ready=rest>=.135f;
        rest=f.State.Node==Node.Idle && !f.Motion.Moving?Math.Min(.2f,rest+f.Input.Dt):0;
        if(f.State.Node!=Node.Dash || f.Cause!=Change.Accelerate || f.State.Gait!=Gait.Sprint ||
           f.Input.Binding.Gait!=Gait.Sprint || f.Input.Input is not (StrideKey.Forward or StrideKey.Back) ||
           !f.Motion.Moving || MathF.Cos(f.Input.Facing-f.Motion.Heading)<.98f)
        {key=StrideKey.None;return;}
        if(ready && f.Age==0)
        {
            key=f.Input.Input;began=now;elapsed=0;yaw=f.Input.Facing;direction=default;
        }
        else if(key!=f.Input.Input || now-began>=Duration || elapsed>=Duration)key=StrideKey.None;
    }

    // Integrate smoothstep over the real frame including any part of
    // the frame outside the window. No time spent blocked is repaid.
    internal float Allowance(in GroundTick tick,bool enabled)
    {
        if(!enabled || !Active || !tick.Manual || tick.Key!=key || tick.Now<began ||
           tick.Now-began>=Duration || elapsed>=Duration || tick.Pressed && elapsed>0 ||
           Math.Abs(Wrap(tick.Yaw-yaw))>1.5f*Rad ||
           direction!=default && Vector2.Dot(Vector2.Normalize(tick.Raw),direction)<.999f)
        {key=StrideKey.None;return 1;}
        // If the graph ran after the motor, the first observed tick has
        // already happened. Start on the first actual, eligible allowance
        // in either order, without asking the motor to replay that tick.
        if(elapsed==0)began=tick.Now;
        direction=Vector2.Normalize(tick.Raw);
        static float Integral(float t)
        {
            float u=Unit(t/Duration);
            return Duration*u*(1-u*u*(1-.5f*u));
        }
        float start=Math.Max(elapsed,(float)(tick.Now-began));
        elapsed=start+tick.Dt;
        return 1-.15f*Unit((Integral(elapsed)-Integral(start))/tick.Dt);
    }
}
