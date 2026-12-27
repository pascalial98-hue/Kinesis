using System.Numerics;
using static Kinesis.MotionMath;

namespace Kinesis;

// Independent critically damped states for the 7 optional ear and tail
// joints. The underlying clip already contains the main arcs. These small
// residuals follow measured acceleration and turning in the current body.
internal sealed class SecondaryMotion(MotionBank bank)
{
    private readonly Vector3[] angles=new Vector3[bank.Joints.Length];
    private readonly Vector3[] speeds=new Vector3[bank.Joints.Length];
    // Even with an inertialized main pose, the game's ear/tail
    // contribution may change on a different tick than the graph serial.
    // Reconcile the visible result only for partially owned joints.
    private struct Follow
    {
        internal Quaternion Last;
        internal Vector3 Spin,Rotation;
        internal float Duration,Age;
        internal bool Valid;
        internal void Finish(ref BonePose p,in Joint joint,float dt,bool cut)
        {
            Age=Math.Min(Duration,Age+dt);
            if(cut && Valid && dt<=.05f)
            {
                float step=Math.Min(.022f,dt)*.81f;
                Quaternion predicted=Exp(Limit(Spin*step,.131f))*Last;
                Rotation=Limit(Log(predicted*Quaternion.Conjugate(p.Rotation)),.58f);
                Duration=joint.Part==Part.Ears?.112f:.196f;
                Age=0;
            }
            if(Age<Duration)
            {
                float retain=1-Ease(Age/Duration);
                p.Rotation=Quaternion.Normalize(Exp(retain*Rotation)*p.Rotation);
            }
            if(Valid)Spin=Limit(Log(p.Rotation*Quaternion.Conjugate(Last))/dt,10);
            Last=p.Rotation;Valid=true;
        }
    }
    private readonly Follow[] follow=new Follow[bank.Joints.Length];
    private int priorSerial,priorSlot;
    internal void Clear()
    {
        Array.Clear(angles);Array.Clear(speeds);Array.Clear(follow);
        priorSerial=priorSlot=0;
    }
    internal static Vector3 Advance(Vector3 x,ref Vector3 v,Vector3 goal,float w,float dt)
    {
        var d=x-goal;
        var a=v+w*d;
        float e=MathF.Exp(-w*dt);
        v=(v-w*dt*a)*e;
        return goal+(d+dt*a)*e;
    }
    internal void Apply(ReadOnlySpan<BonePose> live,BonePose[] pose,bool[] owned,in Gains g,in AnimationFrame frame)
    {
        var m=frame.Motion;
        var source=frame.Input.Binding;
        int slot=(int)source.Gait+(source.NativeLead?8:0)+(source.Paw?16:0)+(source.PawLoop?32:0)+
            (source.Strafe>.36f?64:source.Strafe<-.36f?128:0);
        bool cut=priorSerial!=frame.State.Serial || priorSlot!=slot;
        priorSerial=frame.State.Serial;priorSlot=slot;
        float intensity=frame.State.Group==Branch.Performance?0:frame.Inertia;
        float bend=Math.Clamp(m.TurnRate/8+.32f*frame.Plan.Bend,-1,1)*intensity;
        float load=Math.Clamp(-.64f*frame.Plan.Braking-.50f*frame.Warp.Impact,-1,1)*intensity;
        for(int i=0;i<pose.Length;i++)
        {
            var b=bank.Joints[i];
            if(b.NativePhysics){owned[i]=false;continue;}
            if(b.Part is not (Part.Ears or Part.Tail)){owned[i]=true;continue;}
            float gain=Unit(g.Value(b.Part));
            if(!(gain>0))
            {
                pose[i]=live[i];owned[i]=false;angles[i]=speeds[i]=default;follow[i]=default;continue;
            }
            owned[i]=true;
            float w,amount;
            if(b.Part==Part.Tail){w=16-1.7f*(b.Index-100);amount=.043f;}
            else{w=26;amount=.048f;}
            Vector3 target=new(amount*load,amount*(-bend),.22f*amount*bend);
            if(!frame.Secondary)target=default;
            angles[i]=Advance(angles[i],ref speeds[i],target,w,frame.Input.Dt);
            var p=pose[i];
            // The optional ears retain their existing partial influence even
            // on the staff, so a native jump inherits the visible result.
            if(b.Part==Part.Ears && frame.Aerial.Active)
                p.Rotation=Quaternion.Slerp(p.Rotation,frame.Aerial.Rotation(i),frame.Aerial.Weight);
            p.Rotation=Quaternion.Normalize(Exp(angles[i])*p.Rotation);
            var weight=frame.Tree.Mask.Secondary;
            float mix=gain+(1-gain)*.65f*weight*Math.Min(1,1.6f*gain);
            pose[i]=BonePose.Mix(live[i],p,mix);
            pose[i].Rotation=Quaternion.Normalize(pose[i].Rotation);
            if(frame.Adaptive && gain<.999f)
                follow[i].Finish(ref pose[i],b,frame.Input.Dt,cut);
            else follow[i]=default;
        }
    }
}
