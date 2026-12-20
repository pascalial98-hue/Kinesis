using static Kinesis.MotionMath;

namespace Kinesis;

// Accumulate signed changes of actual travel in a bounded time window.
// Most mouse sweeps are only 2-8 degrees per frame. A per-frame threshold
// misses them entirely, and summing absolute values mistakes weaving for a turn.
internal sealed class CourseGesture
{
    private readonly record struct Change(float Dt,float Radians);

    internal const float Window=.28f,Threshold=89f*Rad;
    private readonly Change[] history=new Change[192];
    private int head,count;
    private float bearing,elapsed,angle,absolute,warm,quiet;
    private Gait gait;
    private StrideKey key;
    private bool held;
    private readonly SprintFlick flick=new();
    private void Empty(){head=count=0;elapsed=angle=absolute=0;flick.Clear();}
    internal void Reset()
    {
        Empty();key=StrideKey.None;gait=Gait.Idle;warm=quiet=0;held=false;
    }
    internal float Sample(float dt,StrideKey input,Gait mode,float heading,bool moving,bool playing,float viewCourse)
    {
        if(input is not (StrideKey.Forward or StrideKey.Back) || mode is not (Gait.Walk or Gait.Run or Gait.Sprint) ||
            !moving || !(dt is >0 and <.096f) || !float.IsFinite(heading))
        { Reset();return 0; }
        if(key!=input || gait!=mode)
        {
            Reset();key=input;gait=mode;bearing=heading;warm=dt;held=playing;
            if(mode==Gait.Sprint)flick.Sample(dt,viewCourse,heading,false);
            return 0;
        }
        float delta=Wrap(heading-bearing);
        bearing=heading;warm=Math.Min(1,warm+dt);
        if(held || playing)
        {
            Empty();
            quiet=playing || Math.Abs(delta)>1.65f*dt?0:quiet+dt;
            held=quiet<.115f;
            return 0;
        }
        if(mode==Gait.Sprint)
        {
            var half=flick.Sample(dt,viewCourse,heading,warm>=.104f);
            if(half!=0){Empty();held=true;quiet=0;}
            return half;
        }
        while(count>0 && (count==history.Length || elapsed+dt-history[head].Dt>=Window))
        {
            var old=history[head];
            head=(head+1)%history.Length;count--;
            elapsed-=old.Dt; angle-=old.Radians;absolute-=Math.Abs(old.Radians);
        }
        history[(head+count++)%history.Length]=new(dt,delta);
        angle+=delta;absolute+=Math.Abs(delta);elapsed+=dt;
        float signed=angle,length=absolute;
        if(elapsed>Window)
        {
            float extra=(elapsed-Window)/history[head].Dt;
            signed-=history[head].Radians*extra;
            length-=Math.Abs(history[head].Radians)*extra;
        }
        if(warm<.104f || Math.Abs(signed)<.81f*length ||
            Math.Abs(signed)<(mode==Gait.Run?116*Rad:Threshold))return 0;
        Empty();held=true;quiet=0;
        return Math.Clamp(signed,-MathF.PI,MathF.PI);
    }
    internal static float Depth(float radians)=>
        .63f+.37f*Ease((Math.Abs(radians)-Threshold)/(75*Rad));
}
