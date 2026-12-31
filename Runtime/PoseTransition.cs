using System.Numerics;
using static Kinesis.MotionMath;

namespace Kinesis;

// Inertialize the difference between the last visible *local* samples and
// the incoming tree. At a cut both the pose and its first derivative are
// matched. The old action is no longer evaluated. All state edges use this
// same path, including interruptions part-way through a previous blend.
internal sealed class PoseTransition(MotionBank bank)
{
    private readonly record struct Residual(Vector3 Rotation,Vector3 Angular,Vector3 Position,Vector3 Linear,float End);
    private readonly Residual[] delta=new Residual[bank.Joints.Length];
    private readonly BonePose[] forecastStart=new BonePose[bank.Joints.Length];
    private bool arcJoin,carry,liveStride,resumeSwing,sideSplice;
    private BonePose pelvis;
    // The previous visual yaw can be entirely different from the
    // native parent during a pivot. Transport the visible pelvis once
    // when yielding to a jump, without carrying the pivot's input.
    internal void CarryBody(BonePose[] solved,Quaternion toLocal,bool seated=false)
    {
        if(!ready)return;
        if(seated)
        {
            // Solver history belongs to the hidden ground graph. Seed all
            // owned joints with the displayed ride; discard its false speed.
            solved.CopyTo(last,0);
            interval=priorInterval=0;
        }
        pelvis=new(Quaternion.Normalize(toLocal*solved[0].Rotation),
            Vector3.Transform(solved[0].Offset,toLocal));
        carry=true;
    }
    private readonly BonePose[] last=new BonePose[bank.Joints.Length];
    private readonly BonePose[] older=new BonePose[bank.Joints.Length];
    private readonly BonePose[] earlier=new BonePose[bank.Joints.Length];
    private float priorInterval;
    private StateKey previous;
    private bool adaptive;
    private int seen;
    private bool landing;
    private bool ready;
    private float elapsed,interval,end;
    internal bool Active=>elapsed<end;
    internal const float Ahead=1/120f;
    internal void Clear()
    {
        ready=adaptive=carry=arcJoin=landing=liveStride=resumeSwing=sideSplice=false;
        priorInterval=interval=elapsed=end=0;seen=0;previous=default;
    }

    // Left Jacobian inverse for a rotation vector. This also handles
    // non-collinear local rotations and q/-q across the hemisphere seam.
    internal static Vector3 Tangent(Vector3 r,Vector3 velocity)
    {
        var a=Vector3.Cross(r,velocity);float t=r.Length();
        float factor=t<.03f?1f/12f+t*t/720f:(1-.5f*t/MathF.Tan(.5f*t))/(t*t);
        return velocity-.5f*a+factor*Vector3.Cross(r,a);
    }
    internal bool NeedsCut(in AnimationFrame frame)
    {
        if(!ready)return true;
        if(seen==frame.State.Serial)return false;
        // Rossi's first step has already yielded to this exact cycle.
        // Preserve the current support foot and its history. A skipped
        // state, interruption or source splice still needs a real cut.
        if(bank.Kit.Rossi && !Active && seen+1==frame.State.Serial &&
           previous is {Node:Node.Start,Gait:Gait.Walk} &&
           frame.State is {Node:Node.Stride,Gait:Gait.Walk} &&
           frame.Cause==Change.Finish && frame.Tree.Sources.Lateral==0 &&
           !frame.Tree.Sources.Entry.Splice && frame.Tree.Basis.Low.Clip==bank.Cycle(Gait.Walk))
        {
            seen=frame.State.Serial;
            previous=frame.State;
            return false;
        }
        return true;
    }
    // The 03 track relinquishes contact projection. Carry the previous
    // solved limb angles into that handoff, preserving the local tangent
    // without interpreting the removal of IK as an angular velocity.
    internal void ReleaseContact(BonePose[] solved)
    {
        if(!ready)return;
        for(int j=0;j<solved.Length;j++)
        {
            if(bank.Joints[j].Index is not (5 or 6 or 18 or 19 or 29 or 30 or 44 or 45))continue;
            var correction=solved[j].Rotation*Quaternion.Conjugate(last[j].Rotation);
            older[j].Rotation=Quaternion.Normalize(correction*older[j].Rotation);
            if(priorInterval>0)earlier[j].Rotation=Quaternion.Normalize(correction*earlier[j].Rotation);
            last[j].Rotation=solved[j].Rotation;
        }
    }
    internal void Begin(in AnimationFrame frame,ReadOnlySpan<BonePose> live,BonePose[] target,BonePose[] next,LegDescriptor prior=default,bool splice=false,bool seated=false)
    {
        sideSplice=splice;
        float weight=splice?.146f:frame.Tree.JoinSeconds;
        arcJoin=frame.State.Group==Branch.Jump;
        bool fromLanding=landing;
        landing=frame.Cause==Change.LateralStop && !frame.Tree.Sources.Stock;
        bool protectedStep=frame.State.Turning || fromLanding || frame.State.Group==Branch.Performance ||
            frame.State is {Node:Node.Brake,Gait:Gait.Run} ||
            frame.State.Node==Node.Dash && previous.Node==Node.Idle ||
            frame.State.Node==Node.Dash && frame.Input.Dt>.024f &&
                prior.Usable && Math.Min(prior.LeftHeight,prior.RightHeight)>.018f;
        bool turn=frame.State.Turning || previous.Turning;
        bool hop=frame.State is {Node:Node.Pivot,Gait:Gait.Run} || previous is {Node:Node.Pivot,Gait:Gait.Run};
        bool quick=Active;
        bool restarting=previous.Node==Node.Brake && frame.Cause==Change.Resume;
        bool abortLaunch=previous.Node==Node.Dash && frame.State.Node==Node.Brake;
        previous=frame.State;
        adaptive=frame.Adaptive && ready && !landing && (splice || frame.Cause!=Change.Acquire);
        // Direct A/D changes can swap two almost opposing lateral hip
        // rotations. Give the whole chain enough time for the arc, or the
        // local speed limiter will leave a large unpaid angle on its last tick.
        float across=0;
        if(adaptive && frame.Cause==Change.Lateral && frame.Tree.Sources.Lateral>.70f)
        {
            float angle=Log(last[1].Rotation*Quaternion.Conjugate(target[1].Rotation)).Length();
            across=Math.Min(.260f,angle*.093f);
        }
        // During a live A/D reversal native pose data can change under
        // us after this cut. A constant offset from the first target would
        // then double the movement. Only the legs use a moving target.
        liveStride=adaptive && !frame.Tree.Sources.Stock && frame.Tree.Sources.NativeSide &&
            frame.State.Gait==Gait.Run && frame.Cause is Change.Lateral or Change.Resume &&
            frame.Tree.Sources.Lateral>.55f;
        // A stop that has already loaded the arms has a different swing
        // from a tap. Let it unwind independently of the planted feet.
        resumeSwing=adaptive && !liveStride && restarting && elapsed>=.086f &&
            frame.State.Gait==Gait.Run && !frame.Tree.Sources.Stock;
        seen=frame.State.Serial;elapsed=end=0;
        bool velocity=ready && interval is >=.001f and <=.068f;
        for(int j=0;j<delta.Length;j++)
        {
            var b=bank.Joints[j];
            // A host channel never receives a residual or extends a body handoff.
            if(b.NativePhysics)continue;
            var from=ready?last[j]:live[j];var dst=target[j];
            bool secondary=b.Part is Part.Ears or Part.Tail;
            float span=weight*(b.Part switch{Part.Leg=>1.015f,Part.Ears=>1.12f,Part.Tail=>1.31f,_=>1});
            if(b.Index==1)span=weight;
            if(landing)
            {
                // Let the pelvis turn first. Hands and tail finish
                // after the footfall. Limit a fast phase's extrapolation.
                span=weight*(b.Part switch
                {
                    Part.Leg=>.96f,Part.Core=>1.07f,Part.Ears=>1.10f,
                    _=>1.32f
                });
            }
            float max=b.Part==Part.Leg?14f:secondary?10f:14f;
            var incoming=Log(next[j].Rotation*Quaternion.Conjugate(dst.Rotation))/Ahead;
            var outgoing=velocity?Log(from.Rotation*Quaternion.Conjugate(older[j].Rotation))/interval:default;
            var v=velocity && b.Index==1?(from.Offset-older[j].Offset)/interval:default;
            float load=0;
            // A turn's first planted step already has a measured trajectory.
            // Keep its fitted lower chain while allowing the torso to carry.
            bool adapt=adaptive && !(b.Part==Part.Leg && protectedStep);
            if(adapt && velocity)
            {
                if(priorInterval is >=.001f and <=.05f)
                {
                    var priorSpin=Log(older[j].Rotation*Quaternion.Conjugate(earlier[j].Rotation))/priorInterval;
                    outgoing=JointContinuity.Slope(outgoing,priorSpin,interval,priorInterval);
                    if(b.Index==1)
                        v=JointContinuity.Slope(v,(older[j].Offset-earlier[j].Offset)/priorInterval,interval,priorInterval);
                }
                load=JointContinuity.Load(b.Index,prior);
                float dt=JointContinuity.Advance(b,frame.Input.Dt,load,hop,turn);
                // A rapid re-press can arrive during knee compression. Its
                // downward leg speed is not the launch speed of the new step.
                if(restarting && b.Part==Part.Leg)dt*=quick?.20f:.55f;
                // A dash interrupted before its first stride still has the
                // authored crouch. Preserve its leg timing into the brake.
                if(abortLaunch && b.Part==Part.Leg)dt*=.30f;
                float limit=b.Part!=Part.Leg?.255f:hop?.006f:turn?.055f:.103f;
                from.Rotation=Quaternion.Normalize(Exp(Limit(outgoing*dt,limit))*from.Rotation);
                if(b.Index==1)from.Offset+=Limit(v*dt,.017f);
            }
            var arc=Quaternion.Normalize(from.Rotation*Quaternion.Conjugate(dst.Rotation));
            var r=Log(arc);
            var spin=Limit(Tangent(r,outgoing-Vector3.Transform(incoming,arc)),max);
            if(adapt)span=JointContinuity.Span(b,weight,r.Length(),spin.Length(),load,
                frame.Cause==Change.Finish,turn,quick);
            Vector3 move=default,drift=default;
            if(adapt && b.Part==Part.Leg && frame.State.Node==Node.Stride &&
               frame.Cause is Change.Shift or Change.Resume && frame.Tree.Sources.Lateral<.01f)
                span=weight*(frame.Cause==Change.Shift?.86f-.08f*load:.92f-.065f*load);
            if(b.Index==1)
            {
                move=from.Offset-dst.Offset;
                drift=Limit(v-(next[j].Offset-dst.Offset)/Ahead,2.2f);
            }
            if(landing)
            {
                // Preserve the pre-cut ground height correction as part of
                // the offset, without counting it as launch velocity.
                if(b.Index==1 && prior.Usable)move=prior.Pelvis-dst.Offset;
                spin=Limit(spin,secondary?5.2f:7f);
                drift=Limit(drift,.72f);
            }
            if(abortLaunch && b.Part==Part.Leg)span=weight*(b.Index==1?1:1.015f);
            if(across>0 && b.Index!=1)
            {
                span=Math.Max(span,across);
                spin=Limit(spin,8);
            }
            if(arcJoin)
            {
                // A jump starts at the bottom of a crouch. A residual
                // measured there would lift the body a second time as
                // the source straightens. Blend from a decaying forecast
                // of the outgoing local transform instead.
                if(b.Index==1 && carry)
                {
                    from=pelvis;
                    carry=false;
                }
                else if(b.Index==1 && prior.Usable)from.Offset=prior.Pelvis;
                forecastStart[j]=from;
                span=weight*(secondary?1.45f:b.Index==1 && frame.State.Node==Node.Takeoff?.82f:
                    b.Part==Part.Leg?1f:1.25f);
                if(b.Index==1)
                {
                    float turnAngle=Log(from.Rotation*Quaternion.Conjugate(dst.Rotation)).Length();
                    span=Math.Max(span,Math.Min(.248f,.081f*turnAngle));
                }
                if(seated)span=Math.Max(span,b.Index==1?.25f:.222f);
                delta[j]=new(default,Limit(outgoing,secondary?5f:9f),default,Limit(v,1.2f),span);
            }
            else if(Forecast(b.Part))
            {
                forecastStart[j]=from;
                span=splice?weight:b.Part==Part.Leg ? weight*(frame.Cause==Change.Resume?.83f:1.47f) : span*1.18f;
                delta[j]=new(r,Limit(outgoing,splice?6.5f:secondary?5:12),default,Limit(v,splice?.74f:1.25f),span);
            }
            else delta[j]=new(r,spin,move,drift,span);
            end=Math.Max(end,span);
        }
    }
    // A re-press during the step must start on the actual fitted legs.
    internal void KeepLanding(BonePose[] pose)
    {
        if(!landing || !Active)return;
        for(int j=0;j<pose.Length;j++)
            if(bank.Joints[j].Part==Part.Leg)last[j]=pose[j];
    }
    private bool Forecast(Part part)=>sideSplice?part is Part.Leg or Part.Core:
        part==Part.Leg?liveStride:resumeSwing;

    // Follow the branch of the log that is closest to the previous
    // frame, even when the live hip crosses the quaternion hemisphere.
    internal static Vector3 ContinuousLog(Quaternion relative,Vector3 previous)
    {
        var angle=Log(relative);
        float a=angle.Length();
        if(a>1e-4f && Vector3.Dot(angle,previous)<a*(a-MathF.PI))
            angle*=1-MathF.Tau/a;
        return angle;
    }
    internal void Resolve(BonePose[] pose,float dt,bool cut)
    {
        if(!cut)elapsed=Math.Min(elapsed+dt,end);
        if(Active)
        {
            for(int j=0;j<pose.Length;j++)
            {
                ref readonly var d=ref delta[j];
                if(elapsed>=d.End)continue;
                float u=elapsed/d.End;
                if(arcJoin)
                {
                    var from=forecastStart[j];
                    float advance=.044f*(1-MathF.Exp(-elapsed/.044f));
                    from.Rotation=Quaternion.Normalize(Exp(d.Angular*advance)*from.Rotation);
                    if(bank.Joints[j].Index==1)from.Offset+=advance*d.Linear;
                    else from.Offset=pose[j].Offset;
                    pose[j]=BonePose.Mix(from,pose[j],Ease(u));
                    continue;
                }
                if(Forecast(bank.Joints[j].Part))
                {
                    var from=forecastStart[j];
                    // Native callbacks can briefly return the forward loop.
                    // Do not extrapolate a whole extra kick on a second splice.
                    float tau=sideSplice?.024f:.056f;
                    float advance=tau*(1-MathF.Exp(-elapsed/tau));
                    float fade=1-Ease(u);
                    from.Rotation=Quaternion.Normalize(Exp(d.Angular*advance)*from.Rotation);
                    var error=ContinuousLog(from.Rotation*Quaternion.Conjugate(pose[j].Rotation),d.Rotation);
                    delta[j]=d with{Rotation=error};
                    pose[j].Rotation=Quaternion.Normalize(Exp(fade*error)*pose[j].Rotation);
                    if(bank.Joints[j].Index==1)
                        pose[j].Offset=Vector3.Lerp(pose[j].Offset,from.Offset+advance*d.Linear,fade);
                    continue;
                }
                float tangent=elapsed*(1-u)*(1-u),fall=1-Ease(u);
                if(landing)tangent*=MathF.Exp(-elapsed/.053f);
                else if(adaptive && bank.Joints[j].Part!=Part.Leg)
                {
                    // Keep the initial tangent. Dampen its tail on larger
                    // opposing impulses so wrists do not overshoot a stop.
                    tangent/=1+2.1f*u*u*Unit(d.Angular.LengthSquared()/49);
                }
                pose[j].Rotation=Quaternion.Normalize(Exp(fall*d.Rotation+tangent*d.Angular)*pose[j].Rotation);
                if(ready && !landing && bank.Joints[j].Part==Part.Leg && bank.Joints[j].Index!=1)
                {
                    // Retiming through a deep pivot can briefly add source
                    // and residual angular velocities in the same direction.
                    var previous=last[j].Rotation;
                    var angle=Log(pose[j].Rotation*Quaternion.Conjugate(previous));
                    float radians=angle.Length();
                    if(radians>15*dt)
                    {
                        float limited=dt*(15+4.8f*MathF.Tanh((radians/dt-15)/4.8f));
                        pose[j].Rotation=Quaternion.Normalize(Exp(angle*(limited/radians))*previous);
                    }
                }
                if(bank.Joints[j].Index==1)pose[j].Offset+=d.Position*fall+d.Linear*tangent;
            }
        }
        // Protect only the pelvis handoff. A quick retimed plant can
        // combine a falling clip with a simultaneous downward residual.
        // Bound the sum, while preserving the source after the handoff.
        if(ready && Active && !landing && !arcJoin)
        {
            float y=last[0].Offset.Y;
            float dy=pose[0].Offset.Y-y;
            float v=dy/dt;
            if(Math.Abs(v)>2.25f)
                pose[0].Offset.Y=y+MathF.CopySign(dt*(2.25f+.54f*MathF.Tanh((Math.Abs(v)-2.25f)/.54f)),dy);
        }
        priorInterval=interval;
        if(ready){older.CopyTo(earlier,0);last.CopyTo(older,0);}
        pose.CopyTo(last,0);
        interval=ready?dt:0;ready=true;
    }
}
