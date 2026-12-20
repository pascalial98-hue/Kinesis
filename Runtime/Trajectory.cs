using System.Numerics;
using static Kinesis.MotionMath;

namespace Kinesis;

// Forecasts are entirely visual. Measured displacement, including zero
// against a wall, has precedence over both the key and the camera.
internal readonly record struct Trajectory(Vector2 Delta,float Speed,float Smoothed,float Heading,
    float Forecast,float TurnRate,float Slope,float Acceleration,float MovingFor,float StillFor,
    float Sweep,float PreviousRig,float Approach,float CameraDelta,bool CameraAligned,
    StrideKey PriorKey,Gait ApproachGait,bool Reverse,bool Began,bool Released,float StandArc,Gait SideGait=Gait.Idle,bool Cross=false)
{
    internal bool Moving=>Speed>.14f;
    internal float Distance=>Delta.Length();
    internal Vector2 Next(float horizon)
    {
        float angle=Wrap(Forecast-Heading);
        var mid=Axis(Heading+.5f*angle);
        float travel=Math.Max(0,Smoothed+.5f*Math.Clamp(Acceleration,-14,14)*horizon)*horizon;
        return mid*(travel*(1-.04166667f*angle*angle));
    }
}

internal sealed class IntentTracker
{
    private readonly CourseGesture gesture=new();
    private SideApproach side;
    private FrameInput last;
    private Vector2 lastDelta;
    private bool valid,combined;
    private float run,rest,filtered,slope,bend,acceleration,lastCourse,priorSpeed;
    private StrideKey stride;
    private float approach,grace,referenceView,stillYaw,standAge,alignTime;
    private bool hasView;
    private Gait gait;
    private static bool PivotGait(Gait g)=>g is Gait.Walk or Gait.Run or Gait.Sprint;
    internal void Clear()
    {
        valid=combined=hasView=false;stride=StrideKey.None;
        last=default;lastDelta=default;side=default;gait=Gait.Idle;
        run=rest=filtered=slope=bend=acceleration=priorSpeed=grace=standAge=alignTime=0;
        gesture.Reset();
    }

    internal bool Observe(in FrameInput f,in Settings opt,in StateKey state,out Trajectory result)
    {
        result=default;
        if(!f.Valid || f.Input==StrideKey.Other){Clear();return false;}
        var dt=f.Dt;
        if(!valid)
        {
            valid=true;last=f;lastCourse=stillYaw=approach=f.RigYaw;
            filtered=priorSpeed=f.Binding.Gait.Nominal();
            return false;
        }
        bool arc=f.Jump.Known || state.Group==Branch.Jump;
        if(arc)
        {
            grace=standAge=0;stride=StrideKey.None;hasView=false;
            gesture.Reset();stillYaw=f.RigYaw;slope=bend=0;
        }
        var d=f.Position-last.Position;
        float length=d.Length(),raw=length/dt;
        if(!float.IsFinite(raw) || length>.96f || Math.Abs(f.Height-last.Height)>(arc?Math.Max(.46f,dt*32f):.46f) || Math.Abs(f.Scale-last.Scale)>.12f)
        { Clear();return false; }
        if(raw>14.5f)
        {
            // A coalesced game update can carry two frame deltas.
            float total=(length+lastDelta.Length())/(last.Dt+dt);
            if(combined || total>13.0f || length>.38f || Vector2.Dot(lastDelta,d)<-.0001f)
            {Clear();return false;}
            raw=total;combined=true;
        }
        else combined=false;
        bool moving=raw>.14f;
        float direction=moving?Bearing(d):lastCourse;
        var mode=f.Binding.Gait;
        var sideGait=side.Observe(f,state,direction,raw,out var sideKey,out var sideReverse,out float incoming);
        bool cross=sideReverse!=Gait.Idle;
        bool lateral=f.Input==StrideKey.Lateral || f.Input.Diagonal() || f.Binding.Strafe!=0 || sideGait!=Gait.Idle || cross;
        // A pure A or D with a forward binding is a directional stride.
        // Dropping one axis of a diagonal must never reverse the other.
        if(lateral || f.Input.Chord() && f.Input!=stride.Pair() ||
           f.Input.Single() && stride.SideKey()!=f.Input.SideKey()){grace=0;hasView=false;}
        bool single=!lateral && f.Input.Single();
        bool prior=stride.Single() && grace>0 && PivotGait(gait);
        var oldKey=prior?stride:StrideKey.None;
        var oldGait=prior?gait:Gait.Idle;
        float oldHeading=prior?approach:lastCourse;
        bool reverse=single && prior && TurnEnvelope.Opposite(stride,f.Input) && (mode==gait || mode==Gait.Idle) &&
                     !f.Binding.Paw && (!f.Binding.NativeLead || gait==Gait.Run);
        bool released=f.Input==StrideKey.None && (last.Input.Single() || last.Input.Chord());
        bool press=single && !last.Input.Single();
        bool view=hasView && prior && float.IsFinite(f.View);
        float cameraDelta=view?Wrap(f.View-referenceView):0;
        float change=moving && rest<=.038f?Wrap(direction-lastCourse):0;
        var smooth=Damp(dt,.063f);
        filtered+=smooth*(raw-filtered);
        acceleration+=Damp(dt,.065f)*(Math.Clamp((filtered-priorSpeed)/dt,-35,35)-acceleration);
        priorSpeed=filtered;
        float curvature=Math.Clamp(change/dt,-12,12);
        bend+=(curvature-bend)*Damp(dt,.052f);
        float grade=!arc && length>.001f?(f.Height-last.Height)/length:0;
        slope+=(Math.Abs(grade)<1.05f?Math.Clamp(grade*2.4f,-1,1)-slope:-slope)*Damp(dt,.135f);
        float predicted=Wrap(direction+Math.Clamp(.072f*bend,-.57f,.57f));
        // The new key can precede its displacement sample. Do not save
        // the outgoing travel vector as the start of a camera gesture
        // under the new key. This grace never delays the physical input.
        float viewCourse=float.IsFinite(f.View)?Wrap(f.View+f.Input.ViewOffset()):float.NaN;
        if(single && state.Moving && f.Input!=last.Input && !reverse)alignTime=.080f;
        if(!single || reverse || moving && float.IsFinite(viewCourse) &&
            Math.Abs(Wrap(direction-viewCourse))<.24f)alignTime=0;
        float sweep=gesture.Sample(dt,f.Input,mode,direction,
            alignTime<=0 && !arc && !lateral && opt.Transitions && opt.Turns && opt.CameraTurns && !f.Binding.NativeLead && !f.Binding.Paw &&
            raw>(mode==Gait.Sprint?1.4f:.68f) && !reverse,state.Turning,
            viewCourse);
        alignTime=Math.Max(0,alignTime-dt);
        float turn=0;
        if(!moving && rest>.120f && !f.Binding.Paw && mode==Gait.Idle && !state.Turning)
        {
            float diff=Wrap(f.RigYaw-stillYaw);
            if(Math.Abs(diff)<.15f){stillYaw=f.RigYaw;standAge=0;}
            else
            {
                standAge+=dt;
                if(Math.Abs(diff)>2.60f && standAge<=.22f)turn=diff;
                if(turn!=0 || standAge>.22f){stillYaw=f.RigYaw;standAge=0;}
            }
        }
        else {stillYaw=f.RigYaw;standAge=0;}
        run=moving?Math.Min(20,run+dt):0;
        rest=moving?0:Math.Min(90,rest+dt);
        result=new(d,raw,filtered,direction,predicted,bend,slope,acceleration,run,rest,
            sweep,last.RigYaw,cross?incoming:oldHeading,cameraDelta,view,cross?sideKey:oldKey,
            cross?sideReverse:oldGait,cross || reverse,press,released,turn,sideGait,cross);

        // Retain a real approach through a native W+S or A+D pause. Never
        // manufacture a reversal from a key held stationary against a wall.
        grace=Math.Max(0,grace-dt);
        if((mode==Gait.Run && gait!=Gait.Run)||f.Binding.Paw){grace=0;hasView=false;}
        if(reverse)
        {
            stride=f.Input;approach=Wrap(oldHeading+MathF.PI);
            // A second jog reversal requires a new outbound stride.
            grace=gait==Gait.Run?0:.22f;
        }
        if(!arc && single && PivotGait(mode) && raw>.6f && !reverse &&
           (mode!=Gait.Run || (run>=.10f && raw>1.1f && (!state.Turning || state.Gait!=Gait.Run || Math.Abs(Wrap(direction-approach))<.85f))) &&
           !(f.Travel.Pivot && f.Travel.Elapsed<=f.Travel.Envelope.Apex) &&
           (!state.Turning || Math.Abs(Wrap(direction-f.Facing))<.63f))
        {
            gait=mode;stride=f.Input;approach=direction;grace=mode==Gait.Run?.202f:.295f;
            hasView=float.IsFinite(f.View) &&
                Math.Abs(Wrap(direction-f.View-f.Input.ViewOffset()))<.40f;
            if(hasView)referenceView=f.View;
        }
        if(f.Input==StrideKey.None)grace=Math.Min(grace,.186f);
        if(moving)lastCourse=direction;
        last=f;lastDelta=d;
        return true;
    }
}
