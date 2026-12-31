using System.Numerics;
using static Kinesis.MotionMath;
namespace Kinesis;

// Positions relative to the current body, in horizontal world axes. Only
// ground receipts and the measured course may guide a prediction. An
// obstruction or a change of input replaces the prediction on the next tick.
internal readonly record struct MotionPlan(Vector2 Near,Vector2 Mid,Vector2 Far,float Bend,float Braking)
{
    internal static MotionPlan Predict(Trajectory m,FrameInput input,float entry)
    {
        var f=input.Travel;
        Vector2 Future(float dt)
        {
            if(f.Pivot)
            {
                float delta=f.Envelope.Signed(f.Elapsed+dt,f.Gain,f.Slope)-f.Scheduled;
                return Axis(entry)*delta;
            }
            if(f.Stop)
            {
                float target=f.Gait==Gait.Walk?Footwork.WalkSlide(f.Elapsed+dt):Footwork.Slide(f.Elapsed+dt);
                return Axis(entry)*(f.Gain*target-f.Scheduled);
            }
            if(!m.Moving)return default;
            float end=Wrap(m.Forecast-m.Heading);
            float yaw=Math.Clamp(m.TurnRate,-4,4)*Math.Min(dt,.23f);
            float heading=m.Heading+.5f*(end+.65f*yaw);
            float speed=Math.Clamp(m.Smoothed+Math.Clamp(m.Acceleration,-10,10)*Math.Min(.13f,.5f*dt),
                0,Math.Max(input.Binding.Gait.Nominal(),m.Smoothed));
            return Axis(heading)*speed*dt;
        }
        var near=Future(.12f);var mid=Future(.30f);var far=Future(.60f);
        float bend=!m.Moving || f.Active || far.LengthSquared()<=.0001f?0:
            Math.Clamp(Wrap(Bearing(far)-m.Heading),-.60f,.60f);
        return new(near,mid,far,bend,Math.Clamp(-m.Acceleration/23,-1,1));
    }
}

internal readonly record struct LegDescriptor(Vector3 Left,Vector3 Right,Vector3 KneeL,Vector3 KneeR,
    float LeftHeight,float RightHeight,Vector3 Pelvis)
{
    internal bool Usable=>Pelvis.Y>.2f;
    internal static float Contact(float h)=>1-Ease((h-.007f)/.063f);
    internal float Cost(in LegDescriptor target)
    {
        float l=Contact(LeftHeight)-Contact(target.LeftHeight),r=Contact(RightHeight)-Contact(target.RightHeight);
        return Vector3.DistanceSquared(Left,target.Left)*14+Vector3.DistanceSquared(Right,target.Right)*14+
            Vector3.DistanceSquared(KneeL,target.KneeL)*6+Vector3.DistanceSquared(KneeR,target.KneeR)*6+
            Vector3.DistanceSquared(Pelvis,target.Pelvis)*8+.42f*(l*l+r*r);
    }
}

internal sealed partial class ContactFit
{
    internal LegDescriptor Features(BonePose[] p,bool remember=false)
    {
        var a=Shape(p,legs[0]);var b=Shape(p,legs[1]);
        float h1=a.Floor(legs[0].Sole[0],Foot.Peet),h2=b.Floor(legs[1].Sole[0],Foot.Peet);
        if(remember)
        {
            pins[0].Last=a;pins[1].Last=b;
            pins[0].LastFloor=h1;pins[1].LastFloor=h2;
        }
        return new(a.Sole,b.Sole,a.Knee,b.Knee,h1,h2,p[waist].Offset);
    }
}

// Small per-gait database. A query is allowed only at gait handoffs.
// The first and final phases of authored pivots are never search targets.
internal sealed partial class PhaseSearch
{
    private sealed record Pool(Clip Source,LegDescriptor[] Poses,Balance[] Body);
    private readonly Pool[] pools=new Pool[4];
    private readonly MotionBank bank;
    private readonly ContactFit shape;
    private readonly BonePose[] work;
    internal int Searches {get;private set;}
    internal int Chosen {get;private set;}
    internal float Reduction {get;private set;}
    internal int WholeBody {get;private set;}
    internal int CadenceMatches {get;private set;}
    internal PhaseSearch(MotionBank bank)
    {
        this.bank=bank;shape=new(bank);work=new BonePose[bank.Joints.Length];
        Prepare(MotionProfile.Authored);
        PrepareSteps();
    }
    internal void Prepare(MotionProfile profile)
    {
        for(int i=1;i<=3;i++)
        {
            var c=profile.Resolve(bank.Cycle((Gait)i));
            if(pools[i]?.Source==c)continue;
            var poses=new LegDescriptor[c.Frames-1];
            var upper=new UpperPose[poses.Length];
            for(int t=0;t<poses.Length;t++)
            {
                var x=c.At(t/60f,Foot.Peet);
                for(int j=0;j<work.Length;j++)
                    work[j]=new(x.Rotation(j),j==0?x.Local(1):default);
                poses[t]=shape.Features(work);
                upper[t]=bank.Posture.Read(work);
            }
            pools[i]=new(c,poses,Balance.Cycle(poses,upper,1/((Gait)i).Period()));
        }
    }
    internal float Select(Gait gait,in PlantHint foot,float original,in MotionPlan path,float cadence=float.NaN,float bias=1)
    {
        if(!foot.Pose.Usable || gait==Gait.Idle)return original;
        Searches++;
        bool full=bias>0 && foot.Body.Pose.Ready;
        bool sync=full && float.IsFinite(cadence);
        if(full)WholeBody++;
        var set=pools[(int)gait];
        var pool=set.Poses;
        int n=pool.Length;
        int current=(int)MathF.Round(Frac(original)*n)%n;
        float best=float.MaxValue,initial=0;
        int selected=current;
        // Compare where the planted ankle would go under the proposed
        // motion. Avoid selecting a leaving foot during a support phase.
        float distance=Math.Min(path.Near.Length(),.15f*gait.Nominal());
        int future=Math.Max(1,(int)MathF.Round(.12f/gait.Period()*n));
        float speed=n/gait.Period();
        // The near horizon carries the support pad. The next two estimate
        // continuing cadence and the amount of course change. Do not force
        // the current pad to stay planted for an entire future stride.
        float drift=0,flow=0;
        int mid=0,far=0;
        if(sync)
        {
            var n1=path.Mid-path.Near;
            var n2=path.Far-path.Mid;
            drift=Unit((.12f*n1.Length()/.18f+.08f*n2.Length()/.30f)/(.20f*gait.Nominal()));
            float straight=n1.Length()*n2.Length();
            flow=straight>.001f?Unit(Vector2.Dot(n1,n2)/straight):0;
            mid=(int)MathF.Round(.30f*speed*float.Lerp(.82f,1,drift));
            far=(int)MathF.Round(.60f*speed*float.Lerp(.82f,1,drift));
        }
        float Beat(int sample,int offset)
        {
            ref readonly var actual=ref pool[(sample+offset)%n];
            int eventIndex=(int)MathF.Round(Frac(cadence)*n);
            ref readonly var desired=ref pool[(eventIndex+offset)%n];
            return Math.Abs(LegDescriptor.Contact(actual.LeftHeight)-LegDescriptor.Contact(desired.LeftHeight))+
                Math.Abs(LegDescriptor.Contact(actual.RightHeight)-LegDescriptor.Contact(desired.RightHeight));
        }
        for(int i=0;i<n;i++)
        {
            ref readonly var pose=ref pool[i];
            ref readonly var later=ref pool[(i+future)%n];
            ref readonly var before=ref pool[(i+n-1)%n];
            float slipL=later.Left.Z-pose.Left.Z+distance;
            float slipR=later.Right.Z-pose.Right.Z+distance;
            float velocity=Vector3.DistanceSquared(foot.VelocityL,Limit((pose.Left-before.Left)*speed,8))+
                Vector3.DistanceSquared(foot.VelocityR,Limit((pose.Right-before.Right)*speed,8));
            float score=pose.Cost(foot.Pose)+.012f*velocity+
                .5f*(LegDescriptor.Contact(foot.Pose.LeftHeight)*slipL*slipL+
                LegDescriptor.Contact(foot.Pose.RightHeight)*slipR*slipR)+.10f*Math.Abs(PhaseError(i/(float)n,original));
            if(full)
            {
                score+=bias*foot.Body.Cost(set.Body[i]);
                if(sync)
                {
                    float error=PhaseError(i/(float)n,cadence);
                    score+=bias*flow*drift*(.115f*Beat(i,mid)+.065f*Beat(i,far)+.65f*error*error);
                }
            }
            if(i==current)initial=score;
            if(score<best){best=score;selected=i;}
        }
        if(best+.15f>=initial || best>.85f*initial)return original;
        if(sync && Math.Abs(PhaseError(selected/(float)n,cadence))<Math.Abs(PhaseError(original,cadence)))CadenceMatches++;
        Chosen++;Reduction+=initial-best;
        return (float)selected/n;
    }
}
