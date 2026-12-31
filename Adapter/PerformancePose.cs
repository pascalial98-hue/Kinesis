using System.Diagnostics;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using Transform=FFXIVClientStructs.Havok.Common.Base.Math.QsTransform.hkQsTransformf;

namespace Kinesis;

internal sealed unsafe partial class LocalAnimation
{
    private FaceLayer face;
    private BonePose[] faceInput;
    private Vector3[] faceScale;
    private int leftWrist,rightWrist;
    private readonly int[] thunderSlots=new int[ThunderBody.Count];
    private readonly Vector3[] thunderJoints=new Vector3[ThunderBody.Count];
    private ThunderReentry? recovery;
    private StagePose shot;
    private Vector3 photoTrim;
    internal bool PhotoApplied
    {
        get { lock(gate)return active && !faulted && !disposed && queued.Photo.Valid && lastPose!=0 && applied==ticket; }
    }

    // A frozen copy may no longer schedule an animation callback. Keep the
    // already-evaluated frame, but follow the current root and edited grip
    // transforms for the renderer. Never request writable bones while held.
    internal bool HoldPhoto(nint actor,CharacterBase* model)
    {
        lock(gate)
        {
            if(!active || faulted || disposed || !queued.Photo.Valid || lastPose==0 ||
               actor!=queued.Player || model==null || (nint)model!=queued.Draw || (nint)model->Skeleton!=queued.Skeleton ||
               !mapValid || model->Skeleton==null)return false;
            var sk=model->Skeleton;
            if(sk->PartialSkeletonCount is 0 or >64 || sk->PartialSkeletons==null)return false;
            var pose=sk->PartialSkeletons[0].GetHavokPose(0);
            if(pose==null || (nint)pose!=previousPose || pose->Skeleton==null || (nint)pose->Skeleton!=mapped ||
               pose->Skeleton->Bones.Length!=mappedCount || (nint)pose->Skeleton->Bones.Data!=bones ||
               pose->ModelPose.Length<mappedCount || pose->ModelPose.Data==null)return false;
            applied=ticket;
            if(shot.Time.Valid)shot=Capture(shot.Time,model,pose,Midlander.Ratio(queued.Body),photoTrim);
            Volatile.Write(ref lastPose,Stopwatch.GetTimestamp());
            return true;
        }
    }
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
        var result=StagePose.ForBody(t,root,left,right,Stopwatch.GetTimestamp(),ratio,trim);
        int middle=bank.Knife is {} knife && t.Frame>=KelubiGrip.First-KelubiGrip.Lead && t.Frame<KelubiGrip.Free
            ?knife.Middle:face.Dagger is {} dagger && dagger.Near(t.Frame)?dagger.Middle:-1;
        if(middle>=0 && t.Loop && ratio>0)
        {
            var turn=data[rightWrist].Rotation;
            Quaternion palm=new(turn.X,turn.Y,turn.Z,turn.W);
            int finger=indices[middle];
            float size=finger>0 && finger<pose->ModelPose.Length
                ?KelubiGrip.HandScale(Vector3.Distance(Read(finger),right)/ratio):1;
            if(palm.LengthSquared() is >.9f and <1.1f)
                result=result with {RightRotation=Quaternion.Normalize(palm),HandSize=size};
        }
        if(!t.Aerial.Active)return result with {Photo=queued.Photo.Valid};
        // Read the live pelvis after the combined body commit. This includes
        // yaw, the torso lean, optional body scaling and the user's height trim.
        var seat=indices[1];
        if(seat<=0 || seat>=pose->ModelPose.Length || !(ratio>.1f))return default;
        var centre=Read(seat);
        var rot=data[seat].Rotation;
        Quaternion rotation=new(rot.X,rot.Y,rot.Z,rot.W);
        if(!(centre.LengthSquared()<36 && rotation.LengthSquared() is >.91f and <1.09f))return default;
        result=result with {Seat=(centre-trim)/ratio,Pelvis=Quaternion.Normalize(rotation),Photo=queued.Photo.Valid};
        if(ThunderBody.Needed(t.Aerial))
        {
            var points=thunderJoints;
            for(int i=0;i<points.Length;i++)
            {
                int slot=thunderSlots[i];
                if(slot<=0 || slot>=pose->ModelPose.Length)return result;
                points[i]=(Read(slot)-trim)/ratio;
                if(!(points[i].LengthSquared()<36))return result;
            }
            result=result with {Body=ThunderBody.From(points)};
            // Cache only numerical link offsets from a verified live pose.
            // The first return can precede the next skeleton callback.
            if(!t.Aerial.Exiting && result.Body.Valid && recovery!=null && !recovery.Ready(t.Aerial.Serial))
            {
                var chain=recovery.Chain;
                var positions=recovery.Positions;
                var orientations=recovery.Orientations;
                for(int i=0;i<chain.Length;i++)
                {
                    int slot=indices[chain[i].Channel];
                    if(slot<=0 || slot>=pose->ModelPose.Length)return result;
                    var r=data[slot].Rotation;
                    positions[i]=Read(slot)/ratio;
                    orientations[i]=new(r.X,r.Y,r.Z,r.W);
                }
                recovery.Measure(t.Aerial.Serial,positions,orientations);
            }
        }
        return result;
    }
}
