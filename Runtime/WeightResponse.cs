using System.Numerics;
using static Kinesis.MotionMath;
namespace Kinesis;

// Presentation only. All history is in world axes, so a turn cannot rotate
// old momentum into the new course. No pose from here participates in clip
// selection, gait phase, foot locking, a later inertia estimate or input.
internal sealed class WeightResponse
{
    // Exact solution of x'' + 2*d*x' + (d*d + w*w)*(x - goal) = 0
    // over dt, with a constant goal. Y carries compression, XZ carry
    // horizontal momentum. Different poles give distal links a later peak.
    private struct Spring
    {
        internal Vector3 X,V;
        internal void Tick(Vector3 goal,float d,float w,float dt)
        {
            var (s,c)=MathF.SinCos(w*dt);
            float e=MathF.Exp(-d*dt),a=e*c,b=e*s/w;
            var y=X-goal;
            X=goal+(a+d*b)*y+b*V;
            V=(a-d*b)*V-(d*d+w*w)*b*y;
        }
    }
    private readonly int[] index=new int[105];
    private readonly BonePose[] legs;
    private Spring belt,spine,ribs,shoulder,forearm,wrist,trim,ends,turn;
    private Vector2 fast,slow,bend;
    private float prevHeight,fallSpeed,left,right,lastYaw,grade,confidence;
    private float missing;
    private Vector2 measured;
    private StrideKey priorKey;
    private static ReadOnlySpan<int> LowerLinks=>[5,6,18,19,29,30,44,45];
    private readonly Quaternion[] released=new Quaternion[8];
    private Vector3 departure;
    private float departureAge;
    private bool leaving;
    private bool ready,air,stored;
    private float gain,hipMix;
    private Vector3 previousLocal;
    private int serial;
    internal Vector3 Shift {get;private set;}
    internal float Landing {get;private set;}
    internal float Load {get;private set;}
    internal WeightResponse(MotionBank bank)
    {
        legs=new BonePose[bank.Joints.Length];
        Array.Fill(index,-1);
        for(int j=0;j<bank.Joints.Length;j++)index[bank.Joints[j].Index]=j;
        ReadOnlySpan<int> required=[1,3,4,5,6,11,12,13,14,15,16,17,18,19,22,23,24,25,26,27,28,29,30,33,34,35,
            36,37,38,39,40,41,44,45,46,47,48,54,55,56,57,58,59,60,63,64,65,100,101,102,103,104];
        foreach(int id in required)if(index[id]<0)throw new InvalidDataException("Body weight channel "+id);
    }
    internal void Clear()
    {
        belt=spine=ribs=shoulder=forearm=wrist=trim=ends=turn=default;
        ready=air=stored=false;left=right=gain=Landing=Load=grade=fallSpeed=confidence=0;
        fast=slow=bend=measured=default;Shift=previousLocal=departure=default;serial=0;hipMix=1;
        missing=departureAge=0;priorKey=StrideKey.None;leaving=false;
    }

    // ReleaseContact needs the old post-IK legs, before our later hip solve.
    internal BonePose[] ContactSource(BonePose[] output)=>stored?legs:output;
    private int J(int id)=>index[id];

    // The game may report no step and then two steps in one frame.
    // Bridge one such sample only during a continuing manual stride.
    // A release, a second empty sample or a key change bypasses the hold.
    private Vector2 Velocity(in AnimationFrame f)
    {
        var m=f.Motion;
        var key=f.Input.Input;
        var v=Axis(m.Heading)*Math.Min(m.Speed,10.5f);
        bool steady=key==priorKey && key is StrideKey.Forward or StrideKey.Back or StrideKey.Lateral &&
            f.State.Node==Node.Stride && !f.Input.Travel.Active;
        priorKey=key;
        if(steady && missing==0 && !m.Moving && measured.LengthSquared()>.36f)
        {
            missing=f.Input.Dt;
            return measured;
        }
        if(steady && missing>0 && m.Distance>measured.Length()*f.Input.Dt*1.4f)
            v=Limit(m.Delta/(missing+f.Input.Dt),10.5f);
        measured=v;missing=0;
        return v;
    }

    private void Integrate(in AnimationFrame f,in LegDescriptor feet,Quaternion visual)
    {
        float dt=f.Input.Dt;
        var m=f.Motion;
        var state=f.State;
        bool flying=state.InAir;
        bool side=f.Input.Input==StrideKey.Lateral || Math.Abs(f.Input.Binding.Strafe)>.06f;
        bool rest=ready && measured.LengthSquared()<.01f && f.Age==0 && state.Node is Node.Start or Node.Dash;
        var v=Velocity(f);
        // The contact at the exact edge still belongs to the stand.
        // Let the first *elapsed* interval load the torso.
        if(rest)v=default;
        float yaw=YawOf(visual,f.Input.RigYaw);
        float l=LegDescriptor.Contact(feet.LeftHeight),r=LegDescriptor.Contact(feet.RightHeight);
        bool performing=state.Group==Branch.Performance;
        if(!ready)
        {
            fast=slow=v;left=l;right=r;prevHeight=f.Input.Height;lastYaw=yaw;
            air=flying;ready=true;gain=f.BodyInertia;
        }
        // Camera drags and changes of facing without actual travel never
        // count as linear force. Remove the 0/double-step sampling pattern.
        fast+=Damp(dt,.029f)*(v-fast);
        var carry=Limit((slow-fast)*.265f,1.18f);
        slow+=Damp(dt,.114f)*(fast-slow);
        gain+=Damp(dt,f.BodyInertia>0?.044f:.026f)*(f.BodyInertia-gain);
        float turnSpeed=Math.Clamp(Wrap(yaw-lastYaw)/dt,-12,12);
        lastYaw=yaw;
        float vy=Math.Clamp((f.Input.Height-prevHeight)/dt,-18,18);
        prevHeight=f.Input.Height;
        Landing=0;
        if(flying)fallSpeed+=Damp(dt,.040f)*(Math.Max(0,-vy)-fallSpeed);
        else
        {
            if(air && state.Node==Node.Land)
                Landing=Math.Clamp(.32f+Math.Max(fallSpeed,-vy)*.116f,.34f,1.55f);
            fallSpeed=0;
        }
        air=flying;
        // Suppress repeated vertical pulses on the stairs. The dedicated
        // terrain layer owns the support plane and the external height.
        grade+=Damp(dt,.154f)*((flying?0:m.Slope)-grade);
        confidence+=Damp(dt,.078f)*((m.Moving && !flying?1:0)-confidence);
        float flat=1-.87f*Ease((Math.Abs(m.Slope)-.09f)/.57f);
        float contact=Math.Max(0,l-left)+Math.Max(0,r-right);
        left=l;right=r;
        float beat=state.Node==Node.Stride && !flying?
            flat*confidence*Ease(m.Smoothed/6)*Math.Min(1,contact):0;
        float catchRun=state.Node==Node.Pivot && state.Gait==Gait.Run?
            Math.Max(0,Math.Min(1,contact))*Ease((f.Age-.157f)/.047f)*(1-Ease((f.Age-.30f)/.08f)):0;
        float pulse=Landing+.132f*beat+.235f*catchRun;
        // The arrival speed is sampled once, not accumulated while a foot
        // is held. Normal gait contacts use the change in supported area.
        if(pulse>0)
        {
            belt.V.Y+=42*pulse;spine.V.Y+=36*pulse;ribs.V.Y+=33*pulse;
            shoulder.V.Y+=29*pulse;forearm.V.Y+=26*pulse;wrist.V.Y+=23*pulse;
            trim.V.Y+=19*pulse;ends.V.Y+=17*pulse;
        }
        // The source clips already contain a strong pivot, full start,
        // brake or jump. Use less extra motion there than on a strafe.
        bool pivot=state.Turning;
        float amount=performing?0:flying?.14f:pivot?.48f:state.Node==Node.Dash?.70f:
            state.Node==Node.Brake?.86f:side?1:.92f;
        float contactBrake=f.Input.Travel.Stop?f.Warp.Impact:0;
        float pressure=performing || flying?0:Unit(.52f*carry.Length()+
            .34f*contactBrake+.20f*f.Warp.Impact);
        var forward=Axis(yaw);
        var across=new Vector2(forward.Y,-forward.X);
        // Shoulder motion initially trails the belt. Late in the first
        // step the runner actively inclines into the new direction.
        var lag=amount*carry;
        float push=Unit(m.Acceleration/18)*confidence*Ease((fast.Length()-slow.Length())/.61f);
        float bank=side || pivot || flying || performing?0:
            Math.Clamp(m.TurnRate*m.Smoothed/18,-1,1)*confidence;
        float hill=.34f*grade*confidence;
        float anticipation=performing?0:confidence*(pivot?.18f:.48f)*push;
        var drive=anticipation*Axis(m.Heading)+hill*forward+.82f*bank*across;
        // Only the genuine arrival has a lingering impulse. Take-off
        // releases the legs and retains the airborne upper-body motion.
        float swing=(performing || flying || side?0:1)*turnSpeed/12;
        turn.Tick(new(swing,bank,0),19,10,dt);
        var mass=XZ(lag)+Vector3.UnitY*pressure;
        var posture=XZ(drive);
        var trunk=mass+posture;
        var lower=XZ(-.54f*lag+.25f*drive)+Vector3.UnitY*pressure;
        // Directional stride poses already bank the pelvis towards the
        // inside foot. Do not stack their steady centripetal displacement
        // a second time. A real strafe still needs its sideways impulse.
        if(!side && !pivot)
        {
            var lateralAxis=XZ(across);
            float curve=Ease(Math.Abs(m.TurnRate)/.82f)*confidence;
            lower-=lateralAxis*(curve*Vector3.Dot(lower,lateralAxis));
        }
        // A deceleration carries the belt forward over the loaded pad,
        // even on a measured stop whose world path is already complete.
        if(!flying && !performing && !pivot)
            lower+=XZ(forward)*(.96f*Math.Max(0,Vector2.Dot(lag,forward))+.13f*contactBrake);
        belt.Tick(lower,29,14,dt);
        spine.Tick(trunk,24,13,dt);
        ribs.Tick(trunk,18,14,dt);
        shoulder.Tick(mass,17,12,dt);
        forearm.Tick(mass,14,11,dt);
        wrist.Tick(mass,12,10,dt);
        trim.Tick(mass,15,10,dt);
        ends.Tick(mass,10,8.5f,dt);
        Load=belt.X.Y;
    }

    // Rotate in the current parent's axes. The same signed lateral load
    // must work on mirrored joints and after the actor turns through pi.
    private Quaternion Rotate(BonePose[] p,int id,Quaternion parent,Vector3 delta)
    {
        ref var q=ref p[J(id)].Rotation;
        if(delta.LengthSquared()>1e-12f)
        {
            var local=Vector3.Transform(delta,Quaternion.Conjugate(parent));
            q=Quaternion.Normalize(Exp(local)*q);
        }
        return parent*q;
    }
    private static Vector3 Tilt(Vector3 load)=>new(load.Z,0,-load.X);

    // At an interrupted step, fade the small *local* corrections into
    // the airborne pose, without running the ground solver or pinning a
    // foot in space. No part of this feeds the next source-pose search.
    private void StoreRelease(BonePose[] p,Quaternion parent)
    {
        departure=Vector3.Transform(Shift,parent);
        for(int i=0;i<LowerLinks.Length;i++)
        {
            int j=J(LowerLinks[i]);
            released[i]=Quaternion.Normalize(p[j].Rotation*Quaternion.Conjugate(legs[j].Rotation));
        }
    }
    private void Release(BonePose[] p,Quaternion inverse,float dt,ContactFit fit,in LegDescriptor feet)
    {
        float t=1-Ease(departureAge/.108f);
        if(t<=0){leaving=false;return;}
        p.AsSpan().CopyTo(legs);stored=true;
        Shift=Vector3.Transform(departure,inverse)*t;
        p[0].Offset+=Shift;
        for(int i=0;i<LowerLinks.Length;i++)
        {
            int j=J(LowerLinks[i]);
            var q=Quaternion.Slerp(Quaternion.Identity,released[i],t);
            p[j].Rotation=Quaternion.Normalize(q*p[j].Rotation);
        }
        float floor=Math.Min(feet.LeftHeight,feet.RightHeight);
        if(floor<.04f)
        {
            // No ground lock. Only undo a possible additional penetration
            // caused by the outgoing layer during the takeoff anticipation.
            float lift=Math.Max(0,Math.Min(.0007f,floor)-fit.Support(p,Foot.Peet).Height);
            p[0].Offset.Y+=lift;
            Shift+=lift*Vector3.UnitY;
        }
        departureAge+=dt;
    }

    internal void Apply(BonePose[] p,bool[] owned,ContactFit fit,in LegDescriptor feet,
        in AnimationFrame f,in Gains gains,Quaternion parent,Quaternion visual)
    {
        bool hadSupport=stored && !leaving;
        stored=false;Shift=default;
        if(f.BodyInertia<=0 && (!ready || gain<.001f) || !gains.Transitions || f.Cause==Change.Demo ||
           f.State.Group==Branch.Performance && f.Age>=.148f)
        {if(ready)Clear();return;}
        bool handoff=serial!=f.State.Serial;
        Integrate(f,feet,visual);
        serial=f.State.Serial;
        float k=gain;
        if(f.State.Group==Branch.Performance)k*=1-Ease(f.Age/.148f);
        var inverse=Quaternion.Conjugate(parent);
        var front=Vector3.Transform(Vector3.UnitZ,visual);
        // Hip motion is relative to the pose, in skeleton units. It cannot
        // change the actor position, turn angle or the standing height.
        if(!f.State.InAir && f.State.Group!=Branch.Performance)
        {
            leaving=false;
            var local=Vector3.Transform(new Vector3(.023f*belt.X.X,0,.023f*belt.X.Z),inverse);
            local.Y=-Math.Clamp(belt.X.Y,0,1.2f)*.011f;
            float soften=1-.70f*Ease((Math.Abs(f.Motion.Slope)-.12f)/.46f);
            float mask=f.State.Turning?.38f:1;
            hipMix+=Damp(f.Input.Dt,.082f)*(mask-hipMix);
            var desired=Limit(local*(k*soften*hipMix),.016f);
            // Preserve the previous *local* transfer on the first sample.
            // In a wide turn the live parent may have changed completely.
            if(handoff)desired=previousLocal;
            else desired=Vector3.Lerp(previousLocal,desired,Damp(f.Input.Dt,.029f));
            previousLocal=desired;
            if(desired.LengthSquared()>1e-11f)
            {
                p.AsSpan().CopyTo(legs);
                Shift=fit.Transfer(p,feet,desired,f.Input.Dt,ref bend);stored=Shift!=default;
                if(stored)StoreRelease(p,parent);
            }
        }
        else
        {
            previousLocal=default;
            if(hadSupport){leaving=true;departureAge=0;}
            if(leaving)Release(p,inverse,f.Input.Dt,fit,feet);
        }
        if(!stored || leaving)bend=default;
        // Upright axis, actor left, and the forward axis can differ
        // from the current rig in a turn. Horizontal forces remain world
        // vectors. Only compression and authored side separation rotate.
        var rightAxis=Vector3.Transform(Vector3.Transform(Vector3.UnitX,visual),inverse);
        var forwardAxis=Vector3.Transform(front,inverse);
        var low=Tilt(Vector3.Transform(spine.X,inverse))*.040f+.018f*spine.X.Y*rightAxis;
        var high=Tilt(Vector3.Transform(ribs.X,inverse))*.056f+.041f*ribs.X.Y*rightAxis;
        var yaw=Vector3.UnitY*(-.042f*turn.X.X);
        var total=Limit((low+high+yaw)*k,.124f);
        var waist=p[J(1)].Rotation;
        var lumbar=Rotate(p,4,waist,.34f*total);
        var back=Rotate(p,11,lumbar,.35f*total);
        var collar=Rotate(p,22,back,.31f*total);
        var stable=-.79f*total+Vector3.UnitY*(.022f*k*turn.X.Y);
        var neck=Rotate(p,33,collar,.56f*stable);
        var head=Rotate(p,46,neck,.44f*stable);
        // The arms hang down. Their inertial swing has the opposite
        // rotation sign to the upward spine. Never touch finger poses.
        var arm=Tilt(Vector3.Transform(shoulder.X,inverse));
        var elbow=Tilt(Vector3.Transform(forearm.X,inverse));
        var hand=Tilt(Vector3.Transform(wrist.X,inverse));
        for(int s=0;s<2;s++)
        {
            float side=s==0?1:-1;
            var outwards=side*forwardAxis;
            var clavicle=Rotate(p,34+s,collar,Limit(k*(-arm*.027f-.011f*shoulder.X.Y*outwards
                -.023f*turn.X.X*Vector3.UnitY),.042f));
            var upper=Rotate(p,47+s,clavicle,Limit(k*(-arm*.092f+.046f*shoulder.X.Y*outwards
                -.024f*turn.X.X*Vector3.UnitY),.116f));
            var lower=Rotate(p,59+s,upper,Limit(k*(-elbow*.061f-.042f*forearm.X.Y*rightAxis),.082f));
            Rotate(p,64+s,lower,Limit(k*(-hand*.051f+.031f*wrist.X.Y*rightAxis),.068f));
        }
        if(!f.Secondary)return;
        var hip=waist*p[J(3)].Rotation;
        // Retain the underlying hair, clothing, ear and tail animation.
        // Add only the residual drag and release from the last few steps.
        Vector3 near=-Tilt(Vector3.Transform(trim.X,inverse))-.57f*trim.X.Y*rightAxis;
        Vector3 far=-Tilt(Vector3.Transform(ends.X,inverse))-.61f*ends.X.Y*rightAxis;
        for(int strip=0;strip<6;strip++)
        {
            var a=Rotate(p,12+strip,hip,.015f*k*near);
            var b=Rotate(p,23+strip,a,.012f*k*(near+far));
            Rotate(p,36+strip,b,.032f*k*far);
        }
        float hair=k*Unit(gains.Hair);
        if(hair>0 && owned[J(54)])
        {
            var a=Rotate(p,54,head,.043f*hair*near);
            Rotate(p,63,a,.074f*hair*far);
            Rotate(p,55,head,.023f*hair*near);Rotate(p,56,head,.023f*hair*near);
        }
        float ears=k*Unit(gains.Ears);
        if(ears>0 && owned[J(57)])
        {
            var lag=ears*(.059f*arm+.041f*shoulder.X.Y*rightAxis);
            Rotate(p,57,head,lag);Rotate(p,58,head,lag);
        }
        float tail=k*Unit(gains.Tail);
        if(tail>0 && owned[J(100)])
        {
            var parentLink=hip;
            for(int i=0;i<5;i++)
            {
                var delta=Vector3.Lerp(near,far,i*.25f);
                // Base runs rearward, so sideways drag first bends in yaw.
                var twist=Vector3.Dot(delta,forwardAxis);
                var sweep=delta+.80f*twist*(Vector3.UnitY-forwardAxis);
                parentLink=Rotate(p,100+i,parentLink,tail*(.015f+.005f*i)*sweep);
            }
        }
    }
}
