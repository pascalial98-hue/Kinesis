using System.Diagnostics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;

namespace Kinesis;

internal sealed unsafe partial class LocalAnimation
{
    // The host may expose a separate facial partial. Never reuse a partial index
    // or a writable pose from another actor, body draw object, or rig revision.
    private bool mergedFace;
    private int portraitPart=-1, portraitCount,portraitSamples;
    private nint portraitRig, portraitNames, portraitPose;
    private long nextPortraitScan;
    private int portraitSession,portraitCycle;
    private bool portraitReported;
    private void ClearPortrait()
    {
        mergedFace=portraitReported=false;
        portraitPart=-1;portraitCount=0;
        portraitRig=portraitNames=portraitPose=0;
        nextPortraitScan=0;
        face.Clear();
    }
    private void NotePortrait(PerformanceTime t)
    {
        if(t.Serial!=portraitSession || t.Cycle!=portraitCycle)
        {
            portraitSession=t.Serial;portraitCycle=t.Cycle;
            portraitSamples=0;
        }
        if(++portraitSamples==1)
            log.Information($"Kinesis facial pose committed, session={t.Serial}, cycle={t.Cycle}, frame={t.Frame:F1}, channels={face.Count}, partial={(mergedFace?0:portraitPart)}.");
    }
    private static bool ValidFacePose(hkaPose* p,hkaPose* body)
    {
        if(p==null || p==body || p->Skeleton==null || p->LocalPose.Data==body->LocalPose.Data)return false;
        var rig=p->Skeleton;
        int n=rig->Bones.Length;
        return n is >=61 and <=PoseEdits.Limit && rig->Bones.Data!=null && rig->ParentIndices.Length>=n &&
            rig->ParentIndices.Data!=null && p->LocalPose.Length>=n && p->ModelPose.Length>=n &&
            p->BoneFlags.Length>=n && p->LocalPose.Data!=null && p->ModelPose.Data!=null && p->BoneFlags.Data!=null;
    }
    private bool ApplyPortrait(CharacterBase* model,hkaPose* body,PerformanceTime time)
    {
        if(!time.Valid || time.Aerial.Active){face.Reset();return false;}
        var sk=model->Skeleton;
        if(sk==null || sk->PartialSkeletons==null || sk->PartialSkeletonCount is <2 or >64)return false;
        int total=sk->PartialSkeletonCount;
        hkaPose* p=portraitPart>0 && portraitPart<total ? sk->PartialSkeletons[portraitPart].GetHavokPose(0):null;
        if(!ValidFacePose(p,body) || (nint)p->Skeleton!=portraitRig ||
           (nint)p->Skeleton->Bones.Data!=portraitNames || p->Skeleton->Bones.Length!=portraitCount)
        {
            face.Clear();portraitPart=-1;
            long now=Environment.TickCount64;
            if(now<nextPortraitScan)return false;
            nextPortraitScan=now+2400;
            for(int j=1;j<total;j++)
            {
                var candidate=sk->PartialSkeletons[j].GetHavokPose(0);
                if(!ValidFacePose(candidate,body))continue;
                var rig=candidate->Skeleton;
                int n=rig->Bones.Length;
                var names=new string?[n];
                var keys=new Dictionary<string,int>(n,StringComparer.Ordinal);
                for(int i=0;i<n;i++)
                {
                    var name=BoneName(rig->Bones.Data+i);names[i]=name;
                    if(name!=null && !keys.TryAdd(name,i))keys[name]=-1;
                }
                if(!face.Bind(keys,names,new ReadOnlySpan<short>(rig->ParentIndices.Data,n)))
                {
                    if(!portraitReported)log.Information($"Kinesis face candidate {j}/{total}, count={n}, root={names[0]}, {face.Mismatch}.");
                    continue;
                }
                p=candidate;portraitPart=j;portraitCount=n;
                portraitRig=(nint)rig;portraitNames=(nint)rig->Bones.Data;
                log.Information($"Kinesis face channels {face.Count}/{face.Count}, partial={j}/{total}, size={n}.");
                break;
            }
            if(!face.Ready)
            {
                if(!portraitReported)log.Information($"Kinesis skipped unmatched face. Partials={total}.");
                portraitReported=true;
                return false;
            }
        }
        if(portraitPose!=(nint)p){portraitPose=(nint)p;face.Reset();}
        var local=p->GetSyncedPoseLocalSpace();
        if(local==null || local->Data==null || local->Length<portraitCount)return false;
        stage.Begin();
        if(!AddFace(time,local->Data) || stage.Count!=face.Count)return false;
        return Commit(p,portraitCount,false);
    }
}
