using System.Numerics;
using static Kinesis.MotionMath;
namespace Kinesis;

// Unit axes in the visual body's frame are continuous across the quaternion
// sign seam. Include collar and elbow motion rather than just the hands.
internal readonly record struct UpperPose(Vector3 Spine,Vector3 Look,Vector3 Left,Vector3 Right,
    Vector3 ForeL,Vector3 ForeR,Vector3 HandL,Vector3 HandR)
{
    internal bool Ready=>Spine.LengthSquared()>.8f;
    internal UpperPose Difference(in UpperPose p,float rate)
    {
        static Vector3 V(Vector3 d,float hz)=>Limit(d*hz,14);
        return new(V(Spine-p.Spine,rate),V(Look-p.Look,rate),V(Left-p.Left,rate),V(Right-p.Right,rate),
            V(ForeL-p.ForeL,rate),V(ForeR-p.ForeR,rate),V(HandL-p.HandL,rate),V(HandR-p.HandR,rate));
    }
    internal float Distance(in UpperPose p)
    {
        static float D(Vector3 x,Vector3 y)=>Vector3.DistanceSquared(x,y);
        return 1.35f*D(Spine,p.Spine)+.55f*D(Look,p.Look)+D(Left,p.Left)+D(Right,p.Right)+
            .70f*(D(ForeL,p.ForeL)+D(ForeR,p.ForeR))+.21f*(D(HandL,p.HandL)+D(HandR,p.HandR));
    }
}

internal sealed class PostureMap
{
    private readonly int[] at=new int[66];
    internal PostureMap(Joint[] joint)
    {
        Array.Fill(at,-1);
        for(int i=0;i<joint.Length;i++)if(joint[i].Index<at.Length)at[joint[i].Index]=i;
        ReadOnlySpan<int> used=[1,4,11,22,33,34,35,46,47,48,59,60,64,65];
        foreach(int id in used)if(at[id]<0)throw new InvalidDataException("Missing pose channel "+id);
    }
    internal UpperPose Read(BonePose[] p)
    {
        Quaternion R(int i)=>p[at[i]].Rotation;
        Quaternion back=R(1)*R(4)*R(11)*R(22);
        var l=back*R(34)*R(47);var r=back*R(35)*R(48);
        var el=l*R(59);var er=r*R(60);
        return new(Vector3.Transform(Vector3.UnitY,back),Vector3.Transform(Vector3.UnitZ,back*R(33)*R(46)),
            Vector3.Transform(Vector3.UnitX,l),Vector3.Transform(-Vector3.UnitX,r),
            Vector3.Transform(Vector3.UnitX,el),Vector3.Transform(-Vector3.UnitX,er),
            Vector3.Transform(Vector3.UnitY,el*R(64)),Vector3.Transform(Vector3.UnitY,er*R(65)));
    }
}

internal readonly record struct Balance(UpperPose Pose,UpperPose Angular,Vector3 Hip)
{
    internal static Balance Capture(in UpperPose now,in UpperPose past,Vector3 hipVelocity,float hz)
        =>new(now,past.Ready?now.Difference(past,hz):default,Limit(hipVelocity,2.5f));
    internal static Balance[] Cycle(LegDescriptor[] poses,UpperPose[] upper,float rate)
    {
        var body=new Balance[poses.Length];
        float hz=poses.Length*rate;
        for(int t=0;t<poses.Length;t++)
        {
            int prev=(t+poses.Length-1)%poses.Length;
            body[t]=Capture(upper[t],upper[prev],(poses[t].Pelvis-poses[prev].Pelvis)*hz,hz);
        }
        return body;
    }
    internal float Cost(in Balance other)
    {
        if(!Pose.Ready || !other.Pose.Ready)return 0;
        return .175f*Pose.Distance(other.Pose)+.0024f*Angular.Distance(other.Angular)+
            .11f*Vector3.DistanceSquared(Hip,other.Hip);
    }
}
