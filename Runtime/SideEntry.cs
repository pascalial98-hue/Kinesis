using static Kinesis.MotionMath;
namespace Kinesis;

// A directional handoff happens *inside* a stride. Preserve both footfall
// clocks and the graph serial. The offsets are zero on a steady diagonal.
internal readonly record struct SideBlend(float Split,float Follow,bool Splice,float Strength,float Lead)
{
    internal bool Moving=>Strength>.0001f;
    internal float Weight(in Joint b,float w)
    {
        if(JointContinuity.Limb(b.Index))return w+Lead+(JointContinuity.Left(b.Index)?Split:-Split);
        if(b.Part==Part.Leg)return w;
        if(b.Part!=Part.Core)return w-1.18f*Follow;
        return w-(b.Index is 4 or 11 or 22 or 33 or 46?.64f:1)*Follow;
    }
}

internal struct SideEntry
{
    private Gait forward;
    private int direction,serial;
    private float lastTarget,velocity,bias,span,settle;

    // Progress lives in the same 0..1 coordinate as the pack mixer. That
    // lets a stop, reversal or gait change take the actual amount immediately.
    internal SideBlend Advance(ref float progress,float target,in StateKey k,in FrameInput f,
        in PlantHint support,float cadence,float fade,bool enabled,bool straight)
    {
        float dt=f.Dt;
        int sign=Math.Sign(f.Binding.Strafe);
        bool available=enabled && k.Gait is Gait.Walk or Gait.Run && k.Node is Node.Start or Node.Stride;
        if(!available || k.Gait!=forward || f.Input is StrideKey.Back or StrideKey.Both)this=default;
        if(sign!=0 && direction!=0 && direction!=sign)
        {
            // A full side reversal already has a graph cut. Blend it once,
            // from the half-finished step to the actual opposite side.
            bool flip=k.Serial!=serial && target==1;
            this=default;
            if(flip)
            {
                progress=1;
                // A walking crossover still needs the swing clearance
                // envelope while the opposite clip takes over.
                if(k.Gait==Gait.Walk){forward=k.Gait;serial=k.Serial;settle=.168f;}
            }
        }
        if(settle>0)
        {
            if(k.Serial==serial && target==1)
            {
                float swing=Ease(settle/.085f);
                settle=Math.Max(0,settle-dt);
                if(settle==0)this=default;
                return new(0,0,false,swing,0);
            }
            this=default;
        }

        if(available && forward==k.Gait && k.Node==Node.Stride && direction==0 && target>0)
        {
            direction=sign;serial=k.Serial;
            // Shorter than a half-cycle. Faster footage already has shorter
            // steps, so use the departing clock instead of world speed.
            span=(k.Gait==Gait.Walk?.290f:.252f)/Math.Clamp(cadence*k.Gait.Period(),1,1.22f);
        }
        if(direction==0 || target<=0 && f.Input!=StrideKey.Lateral)
        {
            // A tap can give us the native forward sample while the side
            // weighting is still in flight. Rejoin from the moving legs,
            // without adding a fading lateral kick to that forward sample.
            bool resume=direction!=0 && k.Gait==Gait.Run && k.Node==Node.Stride &&
                k.Serial!=serial && f.Input==StrideKey.Forward && progress>.115f;
            if(direction!=0)this=default;
            if(available && straight && target==0)forward=k.Gait;
            progress+=Math.Clamp(target-progress,-dt/fade,dt/fade);
            return resume?new(0,0,true,0,0):default;
        }

        // A WA -> A callback can replace a partially blended native skeleton
        // in one tick. Slowing the weight alone cannot mask this source jump.
        bool splice=k.Gait==Gait.Run && progress>.115f &&
            Math.Abs(target-lastTarget)>Math.Max(.215f,10f*dt);
        lastTarget=target;
        float remaining=target-progress;
        if(velocity==0 && Math.Abs(remaining)>.03f)
        {
            float loaded=JointContinuity.Load(6,support.Pose)-JointContinuity.Load(5,support.Pose);
            bias=.092f*loaded-.028f*direction;
        }
        // Acceleration-limited slew. Braking speed is solved over a complete
        // tick, so an intermediate analogue target can settle without ringing.
        float top=1.13f/span,acceleration=9/(span*span);
        float distance=Math.Abs(remaining);
        float half=.5f*acceleration*dt;
        float brake=MathF.Sqrt(2*acceleration*distance+half*half)-half;
        float speed=Math.Min(Math.Max(0,velocity*Math.Sign(remaining))+acceleration*dt,Math.Min(top,brake));
        float step=Math.Clamp(speed*dt,0,distance);
        float travel=MathF.CopySign(step,remaining);
        bool reached=distance<=step+.00001f;
        progress=reached?target:Unit(progress+travel);
        velocity=reached?0:travel/dt;
        float w=Ease(progress);
        float shape=4*w*(1-w)*Math.Clamp(travel/(dt*top),-1,1);
        // During transfer the free foot leads the load-bearing one. Keep
        // each chain together, then allow the chest and hands to follow.
        // The base changes direction now. Reach out a little earlier
        // on a full sidestep, but never amplify a steady diagonal.
        float lead=(k.Gait==Gait.Run?.124f:.088f)*shape*Ease((target-.52f)/.48f);
        var result=new SideBlend(bias*shape,.089f*shape,splice,MathF.Abs(shape),lead);
        if(progress==1 || progress==0 && target==0)this=default;
        return result;
    }
}
