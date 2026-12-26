using System.Numerics;
using static Kinesis.MotionMath;

namespace Kinesis;

// This solver runs in a model-space copy. Its only result is a desired
// pelvis orientation/offset and a lead for the upper spine. No root motion
// is extracted into the world. The game supplies actual ground travel.
internal sealed class BodyWarp
{
    private float origin,baseGoal,arc,offset,viewOrigin,previousCourse,sideOffset;
    private float reach,aim,release,impact,ownYaw,authority;
    private float outgoing,matchOffset,previewAngle,curveLimit,sweepArc,sweepPeak,spin,entrySpin;
    internal float SweepDelay {get;private set;}
    private Vector2 inheritedShift,shift;
    private bool observed,preview,choice,valid;
    internal float Entry=>origin;
    internal float Visible {get;private set;}
    internal void Clear()
    {
        shift=inheritedShift=default;
        valid=preview=observed=choice=false;
        authority=aim=release=offset=spin=entrySpin=SweepDelay=0;
    }

    internal void Enter(StateKey state,StateKey previous,in Trajectory m,in FrameInput f,float angle,float gain,bool adaptive)
    {
        inheritedShift=shift;
        origin=valid?Visible:m.PreviousRig;
        entrySpin=0;
        if(valid && state.Mode==PivotMode.Curve && state.Gait==Gait.Sprint && spin*angle>0)
        {
            // The stricter gate may fire when the game is almost aligned.
            // Spend the carried angular velocity only on the unplayed arc.
            float left=Wrap(m.Heading-origin);
            if(left*angle>0)
                entrySpin=MathF.CopySign(Math.Min(Math.Min(Math.Abs(spin),8f),Math.Abs(left)/(f.Dt+.092f)),spin);
        }
        // Keep the existing visible angular velocity when a walking
        // sweep becomes a turn. Stay inside the remaining course change.
        if(adaptive && valid && state.Mode==PivotMode.Curve && state.Gait==Gait.Walk && spin*angle>0)
        {
            float gap=Wrap(m.Heading-origin);
            if(spin*gap>0)
                entrySpin=MathF.CopySign(Math.Min(Math.Min(Math.Abs(spin)*.85f,11f),.48f*Math.Abs(gap)/f.Dt),spin);
        }
        origin=Wrap(origin+entrySpin*f.Dt);
        sideOffset=0;
        if(state.Mode==PivotMode.Keys && m.Cross)
        {
            // The lateral rig faces across the measured course. Line up
            // during loading so the actual pivot still covers a half-turn.
            sideOffset=Wrap(origin-m.Approach);
            origin=m.Approach;
        }
        ownYaw=origin;
        if(state.Mode==PivotMode.Stationary)origin=Wrap(f.RigYaw-angle);
        previousCourse=m.Heading;
        baseGoal=state.Mode switch
        {
            PivotMode.Keys=>Wrap(m.Approach+MathF.PI),
            PivotMode.Curve or PivotMode.Departure=>m.Heading,
            _=>f.RigYaw
        };
        arc=Wrap(baseGoal-origin);
        if(Math.Abs(arc)>2.75f && (arc>0)!=(state.Side==Side.Left))arc+=arc>0?-MathF.Tau:MathF.Tau;
        observed=choice=false;reach=offset=outgoing=matchOffset=previewAngle=0;
        sweepArc=arc;sweepPeak=Math.Abs(arc);SweepDelay=0;
        curveLimit=state.Mode==PivotMode.Curve && state.Gait==Gait.Sprint?
            float.Lerp(SprintSweep.YawRate,21.8f,Ease((Math.Abs(angle)-1.85f)/.74f)):21.8f;
        preview=state.Mode==PivotMode.Keys && m.CameraAligned;
        viewOrigin=f.View-m.CameraDelta;
        impact=gain;
        release=valid?Wrap(Visible-f.RigYaw):0;
        if(!previous.Turning && authority<=0)release=0;
    }

    internal float ExtendCurve(float angle,in Trajectory m)
    {
        if(!m.Moving)return angle;
        float change=Wrap(m.Heading-previousCourse);previousCourse=m.Heading;
        sweepArc+=change;
        sweepPeak=Math.Max(sweepPeak,Math.Abs(sweepArc));
        return angle*change>0?Math.Clamp(angle+change,-MathF.PI,MathF.PI):angle;
    }

    internal float TurnClock(float age,float dt)
    {
        SweepDelay=SprintSweep.Delay(age,dt,sweepPeak,SweepDelay);
        return age-SweepDelay;
    }

    // Sample a little farther along the *visual* push when the actual
    // steps are already travelling back. Never make up missed displacement.
    internal float MatchDistance(StateKey key,in Trajectory m,float clock,float age,float rate,float dt)
    {
        if(key.Mode!=PivotMode.Keys || key.Gait==Gait.Run || age>.68f)return clock;
        float amount=Vector2.Dot(m.Delta,Axis(baseGoal+offset));
        outgoing+=Math.Max(0,amount);
        float contact=key.Gait==Gait.Sprint?.176f:.213f;
        float speed=key.Gait.Nominal();
        float beyond=Math.Max(age-contact,0);
        float expected=speed*beyond*Ease(beyond/(key.Gait==Gait.Sprint?.42f:.20f));
        float extra=Math.Clamp((outgoing-expected)/speed,-.018f,.087f)*Ease(age/.15f)*(1-Ease((age-.28f)/.34f));
        float adjustment=Math.Clamp(extra-matchOffset,-.32f*dt,.62f*dt);
        matchOffset+=adjustment;
        return clock+adjustment*rate;
    }

    private float Goal(StateKey k,in Trajectory m,in FrameInput f,float age)
    {
        bool keys=k.Mode==PivotMode.Keys;
        bool sweeping=k.Mode==PivotMode.Curve && k.Gait==Gait.Sprint;
        float difference=Wrap(m.Heading-baseGoal);
        bool reliable=m.Speed>(k.Gait==Gait.Sprint?.54f:.26f) &&
            (f.Binding.Gait==k.Gait || f.Binding.Gait==Gait.Idle && m.Speed>1.0f ||
             sideOffset!=0 && SideApproach.Compatible(k.Gait,f.Binding.Gait));
        if(keys && f.Travel.Pivot && f.Travel.Elapsed<=f.Travel.Envelope.Apex)reliable=false;
        float clear=f.Travel.Pivot?f.Travel.Envelope.Apex+.032f:.231f;
        bool outStep=!keys || observed || Math.Abs(difference)<2.55f || age>clear ||
            preview && Math.Abs(Wrap(difference-previewAngle))<.36f;
        if(reliable && outStep)
        {
            previewAngle=difference;
            observed=true;
            if(sweeping)
            {
                // Only extrapolate across a held step when the last real
                // course tracked this view. A free look cannot start a turn.
                preview=float.IsFinite(f.View) &&
                    Math.Abs(Wrap(m.Heading-f.View-f.Input.ViewOffset()))<.32f;
                viewOrigin=f.View-difference;
            }
        }
        else if(preview && float.IsFinite(f.View) && age<.38f &&
            (!observed || sweeping && f.Travel.Mode==Roll.Arc &&
                f.Input.Single()))
        {
            float step=Wrap(f.View-viewOrigin-previewAngle);
            if(Math.Abs(step)>1.48f)preview=false;
            else previewAngle=Math.Clamp(previewAngle+step,-3.35f,3.35f);
        }
        else if(!observed && age>.38f && !m.Moving)
            previewAngle=Wrap(f.RigYaw-baseGoal);
        float target=previewAngle;
        float cap=(k.Gait==Gait.Sprint?24:20)*f.Dt;
        float response=sweeping && age-SweepDelay>SprintSweep.Push?.013f:.018f;
        float correction=Math.Clamp(Wrap(target-offset)*Damp(f.Dt,response),-cap,cap);
        offset+=correction;
        var lean=Math.Clamp(.22f*Wrap(target-offset)+.003f*correction/f.Dt,-.216f,.216f);
        aim+=Damp(f.Dt,.030f)*(lean-aim);
        if(keys && !choice && age<=(k.Gait==Gait.Sprint?.043f:.088f) && Math.Abs(Wrap(Visible-origin))<.033f && Math.Abs(offset)>.038f &&
           arc*offset>0 && Math.Abs(arc+offset)>MathF.PI+.03f)
        {
            arc-=MathF.CopySign(MathF.Tau,arc);
            choice=true;
        }
        return offset;
    }

    internal Warp Evaluate(in StateKey key,in Trajectory m,in FrameInput f,in Settings opt,
        in RootSample root,float age,float depth,float stretch,bool metered,float brakeLead,float rejoin,in FacingBlend steering)
    {
        bool fast=key.Gait==Gait.Sprint;
        float weight=0,target=f.RigYaw,exitHeading=target;
        if(root.Valid)
        {
            float progress=root.Angle;
            float correction=key.Mode==PivotMode.Stationary?0:Goal(key,m,f,age);
            exitHeading=origin+arc+correction;
            if(key.Mode==PivotMode.Curve)
            {
                // Course already changed before threshold crossing.
                // Warp only the remaining arc, once.
                // Compress the long walk pivot's remaining yaw into its
                // first third on a moving course. Keep the leading slope
                // so a single-frame sweep starts without a second windup.
                float portion=Unit(progress/.34f);
                float handoff=key.Gait!=Gait.Walk?progress:portion*(1+portion-portion*portion);
                target=origin+(arc+correction)*handoff;
                if(key.Gait==Gait.Walk && entrySpin*(arc+correction)>0)
                {
                    // Spend the lead only on the unplayed portion of the turn.
                    float lead=Math.Min(Math.Abs(arc+correction)*.46f,Math.Abs(entrySpin)*.035f*Damp(age,.035f));
                    target+=MathF.CopySign(lead*(1-handoff),entrySpin);
                }
            }
            else
            {
                if(key.Gait==Gait.Walk && key.Mode!=PivotMode.Stationary)
                {
                    float warp=Ease((Math.Abs(correction)-.064f)/.58f)*Ease((progress-.12f)/.245f);
                    reach=Math.Max(reach,warp);
                    progress+=(1-progress)*reach;
                }
                // One world heading for both the turn and any course change.
                // The rig's current yaw is removed when the pose is submitted.
                float sideLoad=0;
                if(sideOffset!=0)
                {
                    const float load=.145f;
                    sideLoad=sideOffset*(1-Ease(age/load));
                    float span=key.Gait==Gait.Walk?.36f:.244f;
                    progress=Math.Min(progress,Ease((age-load)/span));
                }
                float redirect=fast && key.Mode!=PivotMode.Keys?Ease(age/.159f):progress;
                target=origin+sideLoad+arc*progress+correction*redirect;
            }
            float cap=f.Dt*(key.Mode==PivotMode.Curve?curveLimit:fast?23.4f:21.8f);
            if(key.Mode==PivotMode.Curve && fast && curveLimit<21.8f)
            {
                float remaining=Math.Abs(Wrap(origin+arc+correction-Visible));
                cap=SprintSweep.RotationStep(f.Dt,age-SweepDelay,curveLimit,remaining);
                target+=entrySpin*age*(1-Ease(age/.062f));
            }
            if(valid && age>0)target=Visible+Math.Clamp(Wrap(target-Visible),-cap,cap);
            weight=sideOffset!=0?1-Ease(rejoin):1-Ease((root.Time/root.Bones.Clip.Duration-.82f)/.18f);
            if(!observed && key.Mode==PivotMode.Stationary)aim=0;
        }
        else
        {
            float remain=1-Ease(age/.157f);
            if(Math.Abs(release)>.0001f && remain>0)
            {
                target=f.RigYaw+release;
                weight=remain;
            }
            aim*=1-Damp(f.Dt,.053f);
            if(steering.Active)
            {
                target=steering.Yaw;
                weight=steering.Authority;
            }
        }
        authority=weight;ownYaw=Wrap(target);
        float visible=Wrap(f.RigYaw+weight*Wrap(ownYaw-f.RigYaw));
        spin=valid?Wrap(visible-Visible)/f.Dt:0;
        Visible=visible;valid=true;
        float u=0,force=0;
        if(key.Node==Node.Brake || key.Mode==PivotMode.Keys)
        {
            bool brake=key.Node==Node.Brake;
            float mag=brake?(fast?.184f:key.Gait==Gait.Run?.087f:.051f):fast?.119f:.049f;
            float peak=brake?(fast?.153f:.112f):fast?.104f:.118f;
            float end=brake?(fast?.485f:.355f):.342f;
            float bell=Ease(age/peak)*(1-Ease((age-peak)/(end-peak)));
            u=mag*bell*impact*opt.BodySway;
            if(metered)
            {
                // Real translation already carries the body. Keep just
                // the local plant / push bias from the 2.2 clip fit.
                // Centre the authored advancing support segment around the
                // real stop. Keep part of the travel in the visual pelvis,
                // giving the IK solver room on both sides of the contact.
                float support=(2*root.Load-1)*.156f*Ease(age/Math.Max(.125f,brakeLead+.038f))
                    *(1-Ease((root.Time-.178f)/.28f));
                float local=brake?0:fast?support:
                    -.053f*MathF.Pow(MathF.Sin(MathF.PI*Unit(age/.234f)),2)
                    +.041f*Ease((age-.12f)/.12f)*(1-Ease((age-.24f)/.17f));
                u=local*opt.BodySway;
            }
            force=!brake&&key.Gait==Gait.Run?JogTurn.Catch(age):bell;
        }
        else if(key.Mode==PivotMode.Curve)
            force=key.Gait==Gait.Run?depth*JogTurn.Catch(age):fast?depth*SprintSweep.Contact(age-SweepDelay):depth*Ease(age/.142f)*(1-Ease((age-.142f)/.24f));
        float amount=1-Ease(age/.145f);
        shift=Limit(inheritedShift*amount+Axis(origin)*u,.20f);
        if(!opt.Transitions)shift=default;
        float look=weight*aim;
        if(key.Node==Node.Stride)
            look=steering.Active?steering.Look:.27f*Math.Clamp(Wrap(Bearing(m.Next(.10f))-m.Heading),-.36f,.36f)*Ease(m.Speed/1.6f);
        // Store only the unplayed visual yaw for the local photo copy.
        // Signed half turns keep the sampled side across the PI boundary.
        float left=root.Valid?Wrap(exitHeading-visible):0;
        if(Math.Abs(left)>2.75f && (left>0)!=(key.Side==Side.Left))left-=MathF.CopySign(MathF.Tau,left);
        return new(ownYaw,weight,look,shift,stretch,force,TurnLeft:left);
    }
}
