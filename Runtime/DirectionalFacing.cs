using static Kinesis.MotionMath;
namespace Kinesis;

// A purely visual response to changing direction buttons. Ground travel
// and the trajectory seen by the pivot and contact solvers stay measured.
internal readonly record struct FacingBlend(float Yaw,float Speed,float Authority,float Bank,float Look)
{
    internal bool Active=>Authority>0;
}

internal struct DirectionalFacing
{
    private StrideKey previous;
    private float yaw,velocity,age,look,sector,neutral;
    private bool circling,active;

    internal FacingBlend Advance(in StateKey state,in FrameInput f,in Trajectory m,
        float visible,bool enabled)
    {
        if(!enabled || !state.Moving || state.Turning || f.Travel.Active || f.Jump.Known ||
           f.Binding.Paw || f.Binding.Strafe!=0 || f.LateralInput || f.AutoRun)
        {this=default;return default;}

        bool moving=f.Input.Direction() && m.Moving && f.Binding.Gait!=Gait.Idle;
        var next=f.Input;
        if(next.Direction() && (moving || previous.Direction() && m.StillFor<.055f))
        {
            neutral=0;
            if(previous.Direction() && previous!=next)
            {
                float step=Wrap(next.ViewOffset()-previous.ViewOffset());
                // Dedicated pivots have priority above. Opposite diagonals
                // have no pivot clip and still require a visual turn.
                if(!active){yaw=visible;velocity=look=0;}
                else if(age>.29f)yaw=visible;
                circling=active && age<.34f && Math.Abs(step)<.84f && step*sector>0;
                sector=step;
                active=true;age=0;
            }
            previous=next;
        }
        else
        {
            // Tolerate a brief button gap while the model is still moving.
            neutral+=f.Dt;
            if(next!=StrideKey.None || neutral>.055f)previous=StrideKey.None;
        }
        if(!active)return default;

        float dt=f.Dt;
        age+=dt;
        // A critically damped angle spring has an exact timestep solution.
        // Follow the actual direction rather than adding another lag to a
        // native parent which may already be interpolating its rotation.
        bool aligned=moving && MathF.Cos(m.Heading-f.Facing)>.72f;
        float target=aligned?m.Heading:f.RigYaw;
        float omega=state.Gait switch {Gait.Walk=>18.5f,Gait.Run=>20f,_=>21f};
        // Consecutive 45 degree steps in one direction form a single
        // continuous arc. A solitary corner still settles promptly.
        if(circling)omega=float.Lerp(14.7f,omega,Ease((age-.20f)/.15f));
        float limit=state.Gait==Gait.Walk?11.2f:13.4f;
        float reach=1.30f*limit/omega;
        float gap=Wrap(yaw-target);
        if(Math.Abs(gap)>MathF.PI-.001f)gap=-MathF.CopySign(MathF.PI,Math.Abs(velocity)>.1f?velocity:sector);
        float delta=Math.Clamp(gap,-reach,reach);
        float decay=MathF.Exp(-omega*dt);
        float c=velocity+omega*delta;
        float stepYaw=(delta+c*dt)*decay-delta;
        yaw=Wrap(yaw+Math.Clamp(stepYaw,-limit*dt,limit*dt));
        velocity=Math.Clamp((velocity-omega*c*dt)*decay,-limit,limit);
        // Hand the last few degrees back to the actual parent even when
        // a drag or a native blend changed its direction during the turn.
        float influence=1-Ease((age-.29f)/.18f);
        if(influence==0){active=false;return default;}
        float load=Unit(m.Smoothed/7.2f);
        float bank=Math.Clamp(velocity/4.15f,-1,1)*load*influence;
        // Let the gaze lead, but don't pass the key's angle discontinuity
        // straight through the spine, especially on a change of turn sign.
        float lead=Math.Clamp(-gap*.16f+velocity*.014f,-.185f,.185f);
        look+=Damp(dt,.051f)*(lead-look);
        return new(yaw,velocity,influence,bank,look*influence);
    }
}
