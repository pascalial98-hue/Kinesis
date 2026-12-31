using System.Numerics;
using static Kinesis.MotionMath;
namespace Kinesis;

internal sealed partial class PhaseSearch
{
    internal int Previews {get;private set;}
    internal int Aligned {get;private set;}
    internal float Saved {get;private set;}

    private readonly record struct Preview(LegDescriptor Legs,Balance Body);

    internal Side DashSide(PlantHint stance,Side fallback)
    {
        float Cost(Side side)
        {
            var clip=bank.Turns.Get(ActionKey.Dash,side).Clip;
            var pose=Read(clip,2/60f);
            return stance.Pose.Cost(pose.Legs)+stance.Body.Cost(pose.Body);
        }
        float left=Cost(Side.Left),right=Cost(Side.Right);
        return Math.Abs(left-right)<.10f?fallback:left<right?Side.Left:Side.Right;
    }

    private Preview Read(Clip source,float t)
    {
        void At(float time)
        {
            var sample=source.At(time,Foot.Peet);
            for(int j=0;j<work.Length;j++)work[j]=new(sample.Rotation(j),j==0?sample.Local(1):default);
        }
        At(t-1f/60);
        var past=bank.Posture.Read(work);
        var hip=work[0].Offset;
        At(t);
        return new(shape.Features(work),Balance.Capture(bank.Posture.Read(work),past,(work[0].Offset-hip)*60,60));
    }

    // Score several moments *inside* the upcoming crossfade. Neither the
    // current action nor an external live sample can be a search destination.
    // Only the lower loop, while it is still fully occluded, can slew.
    internal float Destination(Clip action,Gait gait,float phase,float rate,float now,
        float eventPhase,bool dash)
    {
        var set=pools[(int)gait];
        int n=set.Poses.Length;
        Span<Preview> fading=stackalloc Preview[3];
        Span<int> at=stackalloc int[3];
        float d=action.Duration;
        for(int k=0;k<3;k++)
        {
            float t=d-.26f+.071f*k;
            float delay=dash?BlendTree.LaunchLag(t):0;
            fading[k]=Read(action,t-delay);
            at[k]=(int)MathF.Round(Frac(phase+rate*(t-now))*n);
        }
        Previews++;
        int best=0;
        float cost=float.MaxValue,original=0;
        float before=Math.Abs(PhaseError(phase,eventPhase));
        // Up to two source frames. Do not drift farther from the next
        // game event to obtain an easier arm match.
        for(int step=-2;step<=2;step++)
        {
            float offset=step/(float)n;
            float error=Math.Abs(PhaseError(phase+offset,eventPhase));
            if(error>before+.0001f)continue;
            float score=step*step*.036f+error*error*.85f;
            for(int k=0;k<3;k++)
            {
                int index=(at[k]+step+n)%n;
                ref readonly var transfer=ref fading[k];
                score+=(k==1?1:.58f)*(set.Poses[index].Cost(transfer.Legs)+set.Body[index].Cost(transfer.Body));
            }
            if(step==0)original=score;
            if(score<cost){cost=score;best=step;}
        }
        if(best==0 || cost>=original*.945f || original-cost<.105f)return 0;
        Aligned++;Saved+=original-cost;
        return best/(float)n;
    }
}
