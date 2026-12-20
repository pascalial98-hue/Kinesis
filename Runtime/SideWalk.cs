using System.IO.Compression;
using System.Numerics;
using System.Reflection;
using static Kinesis.MotionMath;

namespace Kinesis;

// The Strafe_F clips each contain one stride. Their source frame rate
// describes sample spacing, not the distance covered by a game step.
internal sealed class SideWalk
{
    private sealed record Loop(Clip Clip,LegDescriptor[] Pose,Balance[] Body);
    private readonly Loop left,right;
    internal readonly float Metres;
    internal SideWalk(MotionBank bank,ShoulderFit? shoulders)
    {
        using var data=bank.Kit.Open("SideWalk.gz")
            ?? throw new InvalidDataException("Missing embedded SideWalk");
        using var input=new GZipStream(data,CompressionMode.Decompress);
        using var r=new BinaryReader(input);
        if(!r.ReadBytes(4).AsSpan().SequenceEqual("SW01"u8))throw new InvalidDataException("Walk format");
        Metres=r.ReadSingle();
        int stride=bank.Joints.Length;
        var shape=new ContactFit(bank);
        var work=new BonePose[stride];
        Loop Read(string name)
        {
            var clip=new Clip(r,stride);
            if(clip.Name!=name || clip.Frames!=81 || clip.From!=Gait.Walk || clip.To!=Gait.Walk)
                throw new InvalidDataException(name);
            MotionProfile.CheckLoop(clip);
            shoulders?.Apply(clip);
            var poses=new LegDescriptor[clip.Frames-1];
            var upper=new UpperPose[poses.Length];
            for(int i=0;i<poses.Length;i++)
            {
                var sample=clip.At(i/60f,Foot.Peet);
                for(int j=0;j<stride;j++)work[j]=new(sample.Rotation(j),j==0?sample.Local(1):default);
                poses[i]=shape.Features(work);
                upper[i]=bank.Posture.Read(work);
            }
            return new(clip,poses,Balance.Cycle(poses,upper,Gait.Walk.Nominal()/Metres));
        }
        left=Read("walk_strafe_l");right=Read("walk_strafe_r");
        if(Metres is not (>.9f and <2.8f) || input.ReadByte()!=-1)throw new InvalidDataException("Walk cycle");
    }

    internal Clip Get(float axis)=>axis<0?left.Clip:right.Clip;
    internal bool Contains(Clip? clip)=>clip==left.Clip || clip==right.Clip;

    // Pick a phase once at engagement or on a side change. Both sources
    // load the same foot at phase zero, unlike the two FF XIV walk loops.
    internal float Match(Clip clip,in PlantHint support,float native,float rate)
    {
        var entry=clip==left.Clip?left:right;
        var pool=entry.Pose;
        var reference=Frac(native+(clip==right.Clip?.5f:0));
        if(!support.Pose.Usable)return reference;
        int n=pool.Length,index=0;
        float best=float.MaxValue;
        for(int i=0;i<n;i++)
        {
            ref readonly var p=ref pool[i];
            ref readonly var before=ref pool[(i+n-1)%n];
            float l=Vector3.DistanceSquared(support.VelocityL,Limit((p.Left-before.Left)*(rate*n),8));
            float r=Vector3.DistanceSquared(support.VelocityR,Limit((p.Right-before.Right)*(rate*n),8));
            float score=p.Cost(support.Pose)+.012f*(l+r)+.12f*Math.Abs(PhaseError((float)i/n,reference));
            if(support.Body.Pose.Ready)score+=.45f*support.Body.Cost(entry.Body[i]);
            if(score<best){best=score;index=i;}
        }
        return (float)index/n;
    }
}
