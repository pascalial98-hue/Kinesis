using System.Diagnostics;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using Transform=FFXIVClientStructs.Havok.Common.Base.Math.QsTransform.hkQsTransformf;

namespace Kinesis;

internal sealed unsafe partial class LocalAnimation
{
    private readonly FaceLayer face;
    private readonly BonePose[] faceInput;
    private readonly Vector3[] faceScale;
    private int leftWrist,rightWrist;
    private StagePose shot;
    internal bool FaceReady=>face.Ready;
    internal StagePose PerformancePose()
    {
        lock(gate)
        {
            if(!active || disposed || faulted || !shot.Time.Valid || shot.Stamp<=0 ||
                Stopwatch.GetElapsedTime(shot.Stamp).TotalMilliseconds>135)return default;
            return shot;
        }
    }
    private bool AddFace(PerformanceTime t,Transform* local)
    {
        if(!face.Open(t))return false;
        for(int i=0;i<face.Count;i++)
        {
            var b=local[face.Slot(i)];
            Quaternion q=new(b.Rotation.X,b.Rotation.Y,b.Rotation.Z,b.Rotation.W);
            Vector3 p=new(b.Translation.X,b.Translation.Y,b.Translation.Z);
            Vector3 s=new(b.Scale.X,b.Scale.Y,b.Scale.Z);
            if(!(q.LengthSquared() is >.90f and <1.10f && p.LengthSquared()<1 && s.LengthSquared()<48))
            {face.Reset();return false;}
            faceInput[i]=new(Quaternion.Normalize(q),p);
            faceScale[i]=s;
        }
        face.Compose(faceInput,faceScale,stage);return true;
    }
    private StagePose Capture(PerformanceTime t,CharacterBase* model,hkaPose* pose,float ratio,Vector3 trim)
    {
        if(!t.Valid || leftWrist<=0 || rightWrist<=0)return default;
        var sk=model->Skeleton->Transform;
        var data=pose->ModelPose.Data;
        Vector3 pos=sk.Position,scale=sk.Scale;
        Quaternion q=sk.Rotation;
        if(!(q.LengthSquared() is >.91f and <1.09f && scale.LengthSquared() is >.1f and <24 &&
            float.IsFinite(pos.LengthSquared())))return default;
        Vector3 Read(int j)=>new(data[j].Translation.X,data[j].Translation.Y,data[j].Translation.Z);
        var left=Read(leftWrist);var right=Read(rightWrist);
        if(!(left.LengthSquared()<64 && right.LengthSquared()<64))return default;
        var root=Matrix4x4.CreateScale(scale)*Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(q))*Matrix4x4.CreateTranslation(pos);
        return StagePose.ForBody(t,root,left,right,Stopwatch.GetTimestamp(),ratio,trim);
    }
}
