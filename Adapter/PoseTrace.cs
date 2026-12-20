using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;

namespace Kinesis;

internal unsafe sealed partial class LocalAnimation
{
    private BodyRead readBefore,readBack;
    private int tracePasses,traceBones;
    private float traceSpin,tracePhase,traceTarget;
    private bool traceOn;
    private readonly int[] probeIndex=new int[6];

    private BodyRead SampleModel(hkaPose* p,CharacterBase* model)
    {
        if(p==null || (nint)p!=previousPose || (nint)p->Skeleton!=mapped || !mapValid ||
           p->ModelPose.Length<mappedCount || p->ModelPose.Data==null)return default;
        var data=p->ModelPose.Data;
        int w=indices[probeIndex[0]],l=indices[probeIndex[1]],r=indices[probeIndex[2]],
            h=indices[probeIndex[3]],fl=indices[probeIndex[4]],fr=indices[probeIndex[5]];
        if(w<=0||l<=0||r<=0||h<=0||fl<=0||fr<=0)return default;
        static Quaternion R(FFXIVClientStructs.Havok.Common.Base.Math.QsTransform.hkQsTransformf* d)
            =>new(d->Rotation.X,d->Rotation.Y,d->Rotation.Z,d->Rotation.W);
        var parent=(Quaternion)model->Skeleton->Transform.Rotation;
        static float Heading(Vector3 v)=>MathF.Atan2(v.X,v.Z);
        return new(R(data+w),R(data+l),R(data+r),data[w].Translation.Y,
            data[h].Translation.Y,data[fl].Translation.Y,data[fr].Translation.Y,
            Heading(Vector3.Transform(Vector3.UnitZ,parent*R(data+w))),
            Heading(Vector3.Transform(Vector3.UnitX,parent*R(data+h))));
    }

    internal Checkpoint Readback(CharacterBase* model)
    {
        lock(gate)
        {
            BodyRead next=default;
            if(traceOn && model!=null && (nint)model==queued.Draw && model->Skeleton!=null &&
               (nint)model->Skeleton==queued.Skeleton && model->Skeleton->PartialSkeletonCount>0 &&
               model->Skeleton->PartialSkeletons!=null)
                next=SampleModel(model->Skeleton->PartialSkeletons[0].GetHavokPose(0),model);
            var sample=new Checkpoint(readBefore,readBack,next,tracePasses,traceBones,traceSpin,
                tracePhase,traceTarget,traceOn && ticket==applied?1:0);
            tracePasses=traceBones=0;traceSpin=tracePhase=traceTarget=0;
            readBefore=readBack=default;traceOn=false;
            return sample;
        }
    }
}
