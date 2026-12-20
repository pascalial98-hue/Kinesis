using static Kinesis.MotionMath;

namespace Kinesis;

// Only a short, settled half-turn with the same key held can become a
// sprint pivot. Observe the camera and the actual travelling direction
// separately. Until both agree, the ordinary sprint receives the whole step.
internal sealed class SprintFlick
{
    internal const float Deadline=.170f, Min=168*Rad, Max=192*Rad;
    private const float StartRate=130*Rad, EndRate=215*Rad, Epsilon=.001f*Rad;
    private float lastView, lastCourse, entry, elapsed, arc, path, quiet, firstInterval;
    private bool valid, active, crossed, blocked;

    internal void Clear()
    {
        valid=active=crossed=blocked=false;
        elapsed=arc=path=quiet=firstInterval=0;
    }

    internal float Sample(float dt,float view,float course,bool ready)
    {
        if(!float.IsFinite(view)){Clear();return 0;}
        bool prior=valid;
        float change=prior?Wrap(view-lastView):0;
        float start=lastCourse;
        float alignment=Wrap(lastView-start);
        valid=true;lastView=view;lastCourse=course;
        if(!prior)return 0;
        float rate=Math.Abs(change)/dt;
        if(!active)
        {
            if(rate<StartRate)return 0;
            active=true;entry=start;firstInterval=dt;
            blocked=!ready || Math.Abs(alignment)>12*Rad;
        }
        else if(firstInterval>0)
        {
            // On coarse updates the initial change can occupy just the
            // end of a long frame. Estimate that fraction only if the
            // subsequent sample is faster. Leave 30+ Hz timing untouched.
            if(firstInterval>1f/30 && rate>0 && arc*change>0)
                elapsed-=Math.Clamp(firstInterval-Math.Abs(arc)/rate,0,.5f*(firstInterval-1f/30));
            firstInterval=0;
        }
        float before=arc;
        arc+=change;path+=Math.Abs(change);
        elapsed+=dt;
        float size=Math.Abs(arc);
        // The signed sum is unwrapped. Passing through pi on the way
        // to a wide pan must not look like a completed half-turn.
        if(size>Max+Epsilon || path-size>8*Rad)blocked=true;
        if(!crossed && size>=Min-Epsilon)
        {
            float u=Unit((Min-Math.Abs(before))/Math.Max(1e-7f,Math.Abs(change)));
            if(elapsed-dt*(1-u)>Deadline+.0001f)blocked=true;
            crossed=true;
        }
        if((!crossed && elapsed>Deadline) || elapsed>Deadline+.100f)blocked=true;
        // A fast middle followed by a long, still-turning tail is a pan.
        // Timestamp the last high angular speed at its sampling midpoint.
        // Never extend the actual deadline for crossing 168 degrees.
        if(rate<(crossed?EndRate:StartRate))quiet+=dt;
        else
        {
            quiet=0;
            if(elapsed>Deadline+Math.Max(.016f,.5f*dt))blocked=true;
        }
        // Wait for the camera to settle before accepting a single
        // threshold crossing. The view can lead motion by a game tick.
        if(crossed && !blocked && quiet>=.012f && size>=Min-Epsilon &&
            Math.Abs(Wrap(course-entry))>=Min-Epsilon && Math.Abs(Wrap(view-course))<9*Rad)
        {
            float result=MathF.CopySign(MathF.PI,arc);
            Clear();
            return result;
        }
        if(quiet>=.052f){Clear();valid=true;}
        return 0;
    }
}
