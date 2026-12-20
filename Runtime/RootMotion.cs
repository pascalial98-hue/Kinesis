using static Kinesis.MotionMath;
namespace Kinesis;

// This is the single (A,B,w) tuple for the body and its authored path.
// It has no access to native coordinates or input callbacks.
internal readonly record struct RootSample(Sample Bones,float Angle,float Travel,float Load=0)
{
    internal bool Valid=>Bones.Clip!=null;
    internal float Time=>(Bones.A+Bones.Weight)/60;
}

internal sealed class PivotPath
{
    internal readonly float[] Yaw,Along;
    internal readonly int Peak,TurnEnd;
    internal bool Translating=>Peak>0;
    internal PivotPath(BinaryReader reader,Clip clip)
    {
        if(reader.ReadString()!=clip.Name || reader.ReadUInt16()!=clip.Frames)
            throw new InvalidDataException("Mismatched motion path "+clip.Name);
        Yaw=new float[clip.Frames];Along=new float[clip.Frames];
        for(int i=0;i<clip.Frames;i++)
        {
            float y=Yaw[i]=reader.ReadSingle(),z=Along[i]=reader.ReadSingle();
            if(!(y is >=0 and <=1 && Math.Abs(z)<20) || i>0 &&
                (y<Yaw[i-1] || Math.Abs(z-Along[i-1])>.40f))
                throw new InvalidDataException("Invalid root track "+clip.Name);
            if(z>Along[Peak])Peak=i;
            if(y<.99999f)TurnEnd=i+1;
        }
        if(Yaw[0]!=0 || Yaw[^1]!=1 || Along[0]!=0 || TurnEnd<2 || TurnEnd>=Yaw.Length ||
            Peak>=Along.Length-1)throw new InvalidDataException("Root endpoints "+clip.Name);
        for(int i=1;i<Along.Length;i++)
            if(i<=Peak?Along[i]<Along[i-1]:Along[i]>Along[i-1] || Peak==0 && Along[i]!=0)
                throw new InvalidDataException("Ambiguous support transfer "+clip.Name);
    }

    // Invert only on the active branch. A position crossed on the way out
    // must not select a frame from the braking branch (or vice versa).
    internal float DistanceTime(float seconds,float discrepancy)
    {
        if(!Translating || Math.Abs(discrepancy)<.0003f)return seconds;
        float f=Math.Clamp(60*seconds,0,Along.Length-1);int i=(int)f;
        bool entering=f<Peak;
        int a=entering?0:Peak,b=entering?Peak:Along.Length-1;
        float actual=float.Lerp(Along[i],Along[Math.Min(i+1,b)],f-i)+discrepancy;
        while(b-a>1)
        {
            int m=(a+b)/2;
            if(entering?Along[m]<actual:Along[m]>actual)a=m;else b=m;
        }
        float travel=Along[b]-Along[a];
        if(Math.Abs(travel)<1e-6f)return seconds;
        return (a+Unit((actual-Along[a])/travel))/60;
    }
}

// Runtime motion clock. No secondary time map in the heading or leg solver.
// The same normalized support cycle is used for an in-place and a travelling
// clip. Where a distance dimension exists, measured travel also drives phase.
internal sealed class MotionCursor
{
    private float previous,bias;
    private int serial;
    internal void Clear(){previous=bias=0;serial=0;}
    private static float Stretch(float seconds,float turnEnd,float start,float span,float duration)
    {
        if(seconds<=start)return 0;
        float t=seconds-start;
        if(t<span)
        {
            float u=t/span;
            return turnEnd*u*u*(1.4f-.4f*u);
        }
        // Hermite return to the normal playback clock. Match velocity
        // at both endpoints, including the leading foot's push-off.
        float recovery=Math.Min(duration-start-span,Math.Max(.19f,(start+span-turnEnd)*2.8f));
        if(recovery<=0 || t>=span+recovery)return seconds;
        float x=(t-span)/recovery;
        return seconds+(turnEnd-start-span)*(1-Ease(x))+
            (1.6f*turnEnd/span-1)*(t-span)*(1-x)*(1-x);
    }
    internal RootSample Read(TurnClip clip,StateKey key,in FrameInput input,float clock,
        float lead,bool metered,bool full)
    {
        bool first=key.Serial!=serial;
        if(first){Clear();serial=key.Serial;}
        float seconds=Math.Max(0,clock-lead);
        if(clip.Path is {} path)
        {
            float end=path.TurnEnd/60f;
            // A very steep root arc needs an angular velocity budget.
            // Walking in place already has a gradual natural turn.
            bool sweep=key.Mode==PivotMode.Curve;
            if(end<.24f)
            {
                float span=sweep?.150f:full?.224f:.198f;
                float settle=sweep?0:Math.Min(.25f*end,.20f*span);
                seconds=sweep && key.Gait==Gait.Sprint?SprintSweep.Time(seconds,end):
                    Stretch(seconds,end,settle,span,clip.Clip.Duration);
            }
            float target=0;
            var step=input.Travel;
            if(metered && step.Pivot && path.Translating && seconds>0)
            {
                float error=step.Metres-step.Scheduled;
                bool sameBranch=(step.Elapsed<step.Envelope.Apex)==(seconds*60<path.Peak);
                if(sameBranch)
                {
                    float corrected=path.DistanceTime(seconds,error);
                    target=Math.Clamp(corrected-seconds,-.042f,.022f)*Ease(seconds/.075f);
                }
            }
            bias+=Math.Clamp(target-bias,-.30f*input.Dt,.30f*input.Dt);
            seconds+=bias;
            if(!first)
            {
                seconds=Math.Clamp(seconds,previous,previous+(end<.24f?1.45f:1.88f)*input.Dt);
                // A coalesced host update can advance the distance several
                // ticks at once. Bound the phase itself, never just the torso.
                // Sweeps begin after the course has already turned. Only the
                // remaining arc is applied by BodyWarp, so a full-circle
                // cap here would throttle an already shortened motion.
                float cap=sweep?1:23.35f*input.Dt/MathF.PI;
                float allowed=clip.Angle(previous)+cap;
                if(clip.Angle(seconds)>allowed)
                {
                    float lo=previous,hi=seconds;
                    for(int i=0;i<13;i++)
                    {
                        float mid=(lo+hi)*.5f;
                        if(clip.Angle(mid)>allowed)hi=mid;else lo=mid;
                    }
                    seconds=lo;
                }
            }
        }
        previous=seconds;
        return clip.At(seconds);
    }
}
