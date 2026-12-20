using System.Numerics;
using static Kinesis.MotionMath;

namespace Kinesis;

// Independent critically damped states for the 11 optional secondary
// joints. The underlying clip already contains the main arcs. These small
// residuals follow measured acceleration and turning in the current body.
internal sealed class SecondaryMotion(MotionBank bank)
{
    private readonly Vector3[] angles=new Vector3[bank.Joints.Length];
    private readonly Vector3[] speeds=new Vector3[bank.Joints.Length];
    // Even with an inertialized main pose, the game's hair/ear/tail
    // contribution may change on a different tick than the graph serial.
    // Reconcile the visible result only for partially owned joints.
    private struct Follow
    {
        internal BonePose Last;
        internal Vector3 Spin,Rate,Rotation,Offset;
        internal float Duration,Age;
        internal bool Valid;
        internal void Finish(ref BonePose p,in Joint joint,float dt,bool cut)
        {
            bool translate=joint.Index==63;
            Age=Math.Min(Duration,Age+dt);
            if(cut && Valid && dt<=.05f)
            {
                float step=Math.Min(.022f,dt)*.81f;
                Quaternion predicted=Exp(Limit(Spin*step,.131f))*Last.Rotation;
                Rotation=Limit(Log(predicted*Quaternion.Conjugate(p.Rotation)),.58f);
                if(translate)Offset=Limit(Last.Offset+Limit(Rate*step,.006f)-p.Offset,.036f);
                Duration=joint.Part==Part.Ears?.112f:joint.Part==Part.Hair?.154f:.196f;
                Age=0;
            }
            if(Age<Duration)
            {
                float retain=1-Ease(Age/Duration);
                p.Rotation=Quaternion.Normalize(Exp(retain*Rotation)*p.Rotation);
                if(translate)p.Offset+=retain*Offset;
            }
            if(Valid)
            {
                Spin=Limit(Log(p.Rotation*Quaternion.Conjugate(Last.Rotation))/dt,10);
                if(translate)Rate=Limit((p.Offset-Last.Offset)/dt,.55f);
            }
            Last=p;Valid=true;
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
    // Six three-link garment chains. Express lag in the visual body's
    // axes before conversion to the current native parent, so the same
    // acceleration moves the hem consistently on both sides of the body.
    private readonly Quaternion[] clothParents=new Quaternion[6];
    internal void Cloth(BonePose[] pose,in AnimationFrame frame)
    {
        if(frame.State.Group==Branch.Performance || !frame.Secondary || frame.Inertia==0)
        {
            for(int i=0;i<pose.Length;i++)
                if(bank.Joints[i].Index is >=12 and <=17 or >=23 and <=28 or >=36 and <=41)
                    angles[i]=speeds[i]=default;
            return;
        }
        float twist=Math.Clamp(frame.Motion.TurnRate/8+.28f*frame.Plan.Bend,-1,1);
        float lag=Math.Clamp(-frame.Plan.Braking-.4f*frame.Warp.Impact,-1,1);
        var hip=Quaternion.Normalize(pose[0].Rotation*pose[1].Rotation);
        for(int i=0;i<pose.Length;i++)
        {
            int id=bank.Joints[i].Index;
            int link=id switch{>=12 and <=17=>0,>=23 and <=28=>1,>=36 and <=41=>2,_=>-1};
            if(link<0)continue;
            int strip=id-(link==0?12:link==1?23:36);
            var parent=link==0?hip:clothParents[strip];
            float w=(.016f+.007f*link)*frame.Inertia;
            var target=new Vector3(w*lag,-w*.65f*twist,-w*.72f*twist);
            angles[i]=Advance(angles[i],ref speeds[i],target,21-5*link,frame.Input.Dt);
            var local=Vector3.Transform(angles[i],Quaternion.Conjugate(parent));
            ref var p=ref pose[i];
            p.Rotation=Quaternion.Normalize(Exp(local)*p.Rotation);
            clothParents[strip]=Quaternion.Normalize(parent*p.Rotation);
        }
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
            if(b.Part is not (Part.Hair or Part.Ears or Part.Tail)){owned[i]=true;continue;}
            float gain=Unit(g.Value(b.Part));
            if(!(gain>0))
            {
                pose[i]=live[i];owned[i]=false;angles[i]=speeds[i]=default;follow[i]=default;continue;
            }
            owned[i]=true;
            float w,amount;
            if(b.Part==Part.Tail){w=16-1.7f*(b.Index-100);amount=.043f;}
            else if(b.Part==Part.Ears){w=26;amount=.048f;}
            else{w=b.Index==63?12:18;amount=b.Index is 55 or 56?.025f:.067f;}
            Vector3 target=new(amount*load,amount*(-bend),.22f*amount*bend);
            if(!frame.Secondary)target=default;
            angles[i]=Advance(angles[i],ref speeds[i],target,w,frame.Input.Dt);
            var p=pose[i];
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
