using FFXIVClientStructs.FFXIV.Client.Game.Character;
using System.Diagnostics;
using static Kinesis.MotionMath;
using Character=FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using System.Numerics;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;

namespace Kinesis;

// One post-animation callback for the pose mixer and the terrain pass.
// The controller, timeline and game object are only read. The only writes
// below are to selected local pose channels at the end of an animation tick.
internal sealed unsafe partial class LocalAnimation : IDisposable
{
    private delegate void AnimationUpdate(nint context, nint request);
    private const string AnimationPass = "48 89 5C 24 ?? 48 89 74 24 ?? 57 48 83 EC 30 F3 0F 10 81 ?? ?? ?? ?? 48 8B FA";
    internal readonly TerrainLayer Terrain;
    private readonly PoseEdits stage=new();
    private readonly object gate = new();
    private MotionBank bank;
    internal PhotoPlayback Photo {get;private set;}
    private PosePipeline mixer;
    private readonly BonePose[] input;
    private readonly int[] indices;
    private readonly IPluginLog log;
    private Hook<AnimationUpdate>? hook;
    private nint mapped, bones, previousPose;
    private int mappedCount,mappedBody;
    private bool mapValid, bulk;
    private bool tried, disposed;
    private volatile bool faulted, active;
    private long ticket, applied;
    private ThunderCarry coveredStage;
    private Request queued;
    private readonly record struct Request(nint Player, uint Entity, ushort Index, nint Draw, nint Skeleton, long Issued,
        AnimationFrame Frame, Gains Gains, int Body, float HeightCm, PhotoOwner Photo,uint Zone,PropSession.StaffTicket Staff);

    private long lastPose;
    internal bool RecentRig=>active && Available && Volatile.Read(ref lastPose)!=0 &&
        Stopwatch.GetElapsedTime(Volatile.Read(ref lastPose)).TotalSeconds<.135;
    internal bool Available => !faulted && hook?.IsEnabled == true;
    internal string Status { get; private set; } = "等待本体";
    internal string RigStatus { get; private set; } = "等待动作";
    internal long Applications { get; private set; }
    internal PlantHint Support { get { lock(gate) return mixer.Support; } }
    internal long Passed { get; private set; }
    internal int MappedCount { get; private set; }
    internal LocalAnimation(MotionBank bank, Performance show, IPluginLog log)
    {
        this.bank=bank;Terrain=new(log);Photo=new(bank);
        face=new(show);faceInput=new BonePose[face.Count];faceScale=new Vector3[face.Count];
        int[] watched=[1,5,6,46,29,30];
        for(int i=0;i<watched.Length;i++) probeIndex[i]=Array.FindIndex(bank.Joints,j=>j.Index==watched[i]); this.log=log;
        input=new BonePose[bank.Joints.Length];
        indices=new int[bank.Joints.Length];
        mixer=new(bank);
    }

    internal void Rebind(KitPlayer player)
    {
        // Allocate before dropping the previous mapping. Keep the single
        // registered animation callback and the existing terrain tracker.
        var body=new PosePipeline(player.Bank);
        var nextPhoto=new PhotoPlayback(player.Bank);
        var portrait=new FaceLayer(player.Show);
        var nextInput=new BonePose[portrait.Count];
        var scales=new Vector3[portrait.Count];
        lock(gate)
        {
            Clear(true);
            bank=player.Bank;
            mixer=body;Photo=nextPhoto;
            face=portrait;faceInput=nextInput;faceScale=scales;
            leftWrist=rightWrist=0;
            portraitSession=portraitCycle=portraitSamples=0;
            applied=ticket;
        }
    }

    internal bool Start(IGameInteropProvider interop, ISigScanner scanner)
    {
        if(tried) return Available;
        tried = true;
        try
        {
            bulk=hkaPose.Addresses.AccessSyncedPoseLocalSpace.Value!=0;
            if(hkaPose.Addresses.GetSyncedPoseLocalSpace.Value==0 ||
               (!bulk && hkaPose.Addresses.AccessBoneLocalSpace.Value==0) ||
               hkaPose.Addresses.GetSyncedPoseModelSpace.Value==0)
            { Status="当前版本缺少本地姿势接口，保持原动作"; return false; }
            if (!scanner.TryScanText(AnimationPass, out var address) || address == 0)
            { Status="未找到本版动画回调，保持原动作"; return false; }
            hook = interop.HookFromAddress<AnimationUpdate>(address, AfterAnimation);
            hook.Enable(); Status="动画回调就绪";
            log.Information("Kinesis visual mixer ready. Local body pose only.");
            return true;
        }
        catch(Exception ex)
        {
            Status="动画接口未启用"; faulted=true;
            log.Error(ex, "Kinesis could not start the visual mixer");
            return false;
        }
    }

    internal void Submit(nint owner, uint entity, ushort index, CharacterBase* model,
        AnimationFrame frame,Gains gains,int body,float heightCm,bool tracing=false,PhotoOwner photo=default,uint zone=0,bool covered=false,
        PropSession.StaffTicket staff=default)
    {
        lock (gate)
        {
            if (disposed || faulted || model==null || model->Skeleton==null || !frame.Active || !Midlander.Supports(body))
            { active=false; mixer.Reset(); return; }
            queued=new(owner,entity,index,(nint)model,(nint)model->Skeleton,
                Stopwatch.GetTimestamp(),frame,gains,body,heightCm,photo,zone,staff);
            traceOn=tracing;ticket++; active=true;
            if(covered && coveredStage.Continue(new(owner,(nint)model,entity,index),frame,queued.Issued,out var follow,recovery))
            {
                shot=follow;applied=ticket;
                if(!photo.Valid)Photo.Remember(frame,new(entity,zone),Environment.TickCount64);
            }
        }
    }

    internal void ForgetPhoto()
    {
        lock(gate)Photo.Clear();
    }

    internal void Clear(bool modelChanged=false)
    {
        lock(gate)
        {
            active=false; mixer.Reset(); shot=default;coveredStage=default;recovery?.Reset();face.Reset();queued=default;traceOn=false;Volatile.Write(ref lastPose,0);
            if(modelChanged)
            {
                mapped=bones=previousPose=0;ClearPortrait();
                mapValid=false; mappedCount=0; MappedCount=0; RigStatus="等待动作";
            }
        }
    }

    private void AfterAnimation(nint context,nint request)
    {
        hook!.Original(context,request);
        if(faulted || (!active&&!Terrain.Pending))return;
        try
        {
            lock(gate)
            {
                if(disposed||faulted)return;
                bool terrain=Terrain.Begin();
                bool apply=active && ticket!=applied;
                nint skip=active?queued.Player:0;
                if(traceOn)tracePasses++;
                if(apply)
                {
                    Passed++;
                    if(Stopwatch.GetElapsedTime(queued.Issued).TotalMilliseconds>100)
                    {active=false;mixer.Reset();}
                    else if(Mix(queued,terrain))
                    {applied=ticket;Volatile.Write(ref lastPose,Stopwatch.GetTimestamp());}
                }
                if(terrain)
                {
                    try{TerrainOnly(skip);}
                    catch(Exception e){Terrain.Fault(e);}
                }
            }
        }
        catch(Exception ex)
        {
            active=false; faulted=true; Status="姿势混合已停止，游戏保留原动作";
            log.Error(ex,"Kinesis stopped the pose mixer after a fault");
        }
    }

    internal static string? BoneName(hkaBone* bone)
    {
        var ptr=(byte*)((nint)bone->Name.StringAndFlag & ~(nint)1);
        if(ptr==null) return null;
        int n=0;
        while(n<96 && ptr[n]!=0) n++;
        return n is 0 or 96 ? null : System.Text.Encoding.UTF8.GetString(ptr,n);
    }

    private bool Map(hkaSkeleton* rig, int count)
    {
        if(mapped==(nint)rig && bones==(nint)rig->Bones.Data && mappedCount==count) return mapValid;
        mapped=(nint)rig; bones=(nint)rig->Bones.Data; mappedCount=count; mapValid=false;
        mixer.Reset(); MappedCount=0;
        RigStatus="本体骨架不匹配";
        var lookup=new Dictionary<string,int>(count,StringComparer.Ordinal);
        var all=new string?[count];
        for(int i=0;i<count;i++)all[i]=BoneName(rig->Bones.Data+i);
        if(!Midlander.Bind(bank.Joints,all,new ReadOnlySpan<short>(rig->ParentIndices.Data,count),
            lookup,indices,out int matched,out string missing))
        {
            RigStatus="缺失主关节或父级不同 · "+missing;
            log.Warning($"Kinesis skipped this rig at {missing}.");
            return false;
        }
        MappedCount=matched;
        ClearPortrait();
        bool ok=face.Bind(lookup,all,new ReadOnlySpan<short>(rig->ParentIndices.Data,count));
        mergedFace=ok;
        lookup.TryGetValue("j_te_l",out leftWrist);
        lookup.TryGetValue("j_te_r",out rightWrist);
        if(bank.Kit.Thunder)
        {
            recovery=new ThunderReentry(bank.Joints);
            var names=ThunderBody.Names;
            for(int i=0;i<thunderSlots.Length;i++)
                lookup.TryGetValue(names[i],out thunderSlots[i]);
        }
        log.Information($"Kinesis body face={ok}, grips={leftWrist>0 && rightWrist>0}, face keys={all.Count(x=>x?.StartsWith("j_f_")==true)}, {face.Mismatch}.");
        mapValid=true;
        RigStatus=$"已核对 {MappedCount}/{indices.Length} 个关节";
        log.Information($"Kinesis rig mapped {MappedCount}/{indices.Length}, local count {count}, body {mappedBody:D4}.");
        return true;
    }

    private bool Mix(in Request r,bool terrain)
    {
        // Never retain or use a Havok pointer from the previous frame.
        var mgr=GameObjectManager.Instance();
        if(mgr==null) return false;
        var objects=mgr->Objects.IndexSorted;
        if(r.Index>=objects.Length) return false;
        var obj=objects[r.Index].Value;
        bool copy=r.Photo.Valid;
        if(copy!=FFXIVClientStructs.FFXIV.Client.Game.GameMain.IsInGPose())return false;
        if(copy)
        {
            if(!PhotoActor.Matches(r.Photo,objects[0].Value,obj))return false;
            terrain=false;
        }
        else if(r.Index!=0)return false;
        if(obj==null || (nint)obj!=r.Player || obj->EntityId!=r.Entity || obj->DrawObject==null ||
           (nint)obj->DrawObject!=r.Draw || !obj->DrawObject->IsVisible) return false;
        var model=(CharacterBase*)obj->DrawObject;
        float ratio=Midlander.Ratio(r.Body);
        if(ratio==0 || model->GetModelType()!=CharacterBase.ModelType.Human || (int)((Human*)model)->RaceSexId!=r.Body)return false;
        if(!copy && (((Character*)obj)->IsWeaponDrawn || ((Character*)obj)->IsJumping() && !r.Frame.Input.Jump.Known ||
           ((Character*)obj)->Mode!=CharacterModes.Normal ||
           ((Character*)obj)->MoveController.MovementState!=MovementStateOptions.Normal ||
           ((Character*)obj)->MoveController.IsSwimming))return false;
        var skeleton=model->Skeleton;
        if(skeleton==null || (nint)skeleton!=r.Skeleton || skeleton->PartialSkeletonCount is 0 or > 64 ||
           skeleton->PartialSkeletons==null) return false;
        var pose=skeleton->PartialSkeletons[0].GetHavokPose(0);
        if(pose==null || pose->Skeleton==null) return false;
        var rig=pose->Skeleton;
        int n=rig->Bones.Length;
        if(mappedBody!=r.Body)
        {
            mappedBody=r.Body;mapped=bones=previousPose=0;
            mapValid=false;ClearPortrait();mixer.Reset();face.Reset();
            Volatile.Write(ref lastPose,0);
        }
        if(n is < 96 or > 1024 || rig->Bones.Data==null || rig->ParentIndices.Length<n || rig->ParentIndices.Data==null
            || pose->LocalPose.Length<n || pose->ModelPose.Length<n || pose->BoneFlags.Length<n ||
            pose->LocalPose.Data==null || pose->ModelPose.Data==null || pose->BoneFlags.Data==null || !Map(rig,n)) return false;
        if(previousPose!=(nint)pose)
        {
            previousPose=(nint)pose; mixer.Reset();face.Reset();
        }
        var local=pose->GetSyncedPoseLocalSpace();
        if(local==null || local->Data==null || local->Length<n) return false;
        for(int j=0;j<indices.Length;j++)
        {
            var index=indices[j];
            if(index<1){ input[j]=new(Quaternion.Identity,default);continue; }
            var x=local->Data+index;
            var q=new Quaternion(x->Rotation.X,x->Rotation.Y,x->Rotation.Z,x->Rotation.W);
            if(!(q.LengthSquared() is >.88f and <1.12f)) return false;
            var off=new Vector3(x->Translation.X,x->Translation.Y,x->Translation.Z);
            if(!float.IsFinite(off.LengthSquared())) return false;
            input[j]=new(Quaternion.Normalize(q),off);
        }
        input[0]=Midlander.ToSource(input[0],ratio);
        // Sample the native side pose only from this animation pass.
        // Unsupported motion that appeared after Update still vetoes it.
        var bindings=copy?default:GamePhase.Observe(model,r.Body,true);
        if(bindings.Blocked){mixer.Reset();Volatile.Write(ref lastPose,0);return false;}
        // The first launch control can appear between the two callbacks.
        // Yield this tick, but keep the last visible tangent for the jump.
        if(bindings.Jump.Known && !r.Frame.Input.Jump.Known)return false;
        if(traceOn)readBefore=SampleModel(pose,model);
        var root=local->Data[0].Rotation;
        var world=skeleton->Transform.Rotation;
        Quaternion parent=new Quaternion(world.X,world.Y,world.Z,world.W)*new Quaternion(root.X,root.Y,root.Z,root.W);
        if(!(parent.LengthSquared() is >.91f and <1.09f))return false;
        var frame=r.Frame;
        var here=new Vector2(obj->Position.X,obj->Position.Z);
        if(!mixer.Evaluate(input,frame,r.Gains,Quaternion.Normalize(parent),here,skeleton->Transform.Scale.Z,copy,ratio))return false;
        if(traceOn)
        {
            tracePhase=frame.Tree.Basis.Phase;
            traceSpin=Wrap(frame.Warp.Heading-YawOf(parent,frame.Input.RigYaw))*frame.Warp.Authority*Deg;
            traceTarget=mixer.Grip;
        }
        mixer.StageBody(stage,indices,ratio);
        if(terrain && !frame.Aerial.Active && !frame.State.InAir && !frame.Input.Jump.Known &&
           !(frame.Tree.Skip.Active && mixer.Support.Height>.025f))
        {
            try{Terrain.Merge(obj,pose,local->Data,n,stage,mixer.Support.Height,TerrainGait.From(frame,mixer.Support));}
            catch(Exception e){Terrain.Fault(e);}
        }
        var rs=local->Data[0].Scale;
        var ws=skeleton->Transform.Scale;
        var trim=Midlander.Trim(stage,indices[0],r.HeightCm,new(world.X,world.Y,world.Z,world.W),new(ws.X,ws.Y,ws.Z),
            new(root.X,root.Y,root.Z,root.W),new(rs.X,rs.Y,rs.Z));
        var timing=PerformanceTime.At(frame);
        bool facial=mergedFace && AddFace(timing,local->Data);
        if(!Commit(pose,n,traceOn))return false;
        if(!mergedFace)facial=ApplyPortrait(model,pose,timing);
        if(facial)NotePortrait(timing);
        shot=Capture(timing,model,pose,ratio,trim);
        if(!copy && frame.Aerial.Active && !frame.Aerial.IsThunder)r.Staff.Commit(shot);
        coveredStage.Bind(new(r.Player,r.Draw,r.Entity,r.Index),frame,shot);
        // Only bookmark a frame that reached the actual body. Dropped or
        // vetoed requests must not turn into poses when the scene changes.
        if(copy)photoTrim=trim;
        else Photo.Remember(frame,new(r.Entity,r.Zone),Environment.TickCount64);
        if(traceOn)readBack=SampleModel(pose,model);

        Applications++;
        return true;
    }

    // A normal standing emote or a nearby actor may use terrain without
    // a motion pack. Never run a second solve over the controlled pose.
    private void TerrainOnly(nint skip)
    {
        var manager=GameObjectManager.Instance();
        if(manager==null)return;
        var objects=manager->Objects.IndexSorted;
        foreach(var (key,a) in Terrain.Tracks)
        {
            if(key==skip||a.Index>=objects.Length)continue;
            var obj=objects[a.Index].Value;
            if((nint)obj!=key||!Terrain.Current(obj,a,out _))continue;
            var sk=((CharacterBase*)obj->DrawObject)->Skeleton;
            if(sk->PartialSkeletonCount is 0 or >64||sk->PartialSkeletons==null)continue;
            var p=sk->PartialSkeletons[0].GetHavokPose(0);
            if(p==null||p->Skeleton==null)continue;
            var rig=p->Skeleton;
            int n=rig->Bones.Length;
            if(n is < 10 or > PoseEdits.Limit || rig->Bones.Data==null || rig->ParentIndices.Length<n || rig->ParentIndices.Data==null ||
                p->LocalPose.Length<n||p->ModelPose.Length<n||p->BoneFlags.Length<n||
                p->LocalPose.Data==null||p->ModelPose.Data==null||p->BoneFlags.Data==null)continue;
            var src=p->GetSyncedPoseLocalSpace();
            if(src==null||src->Data==null||src->Length<n)continue;
            stage.Begin();
            Terrain.Merge(obj,p,src->Data,n,stage,float.NaN);
            if(stage.Count>0)Commit(p,n,false);
        }
    }
    private bool Commit(hkaPose* pose,int n,bool trace)
    {
        if(stage.Count==0)return true;
        if(!stage.Valid(n))return false;
        var dest=bulk?pose->AccessSyncedPoseLocalSpace():pose->GetSyncedPoseLocalSpace();
        if(dest==null||dest->Data==null||dest->Length<n)return false;
        for(int k=0;k<stage.Count;k++)
        {
            int index=stage.Keys[k];
            if(trace)traceBones++;
            var bone=bulk?dest->Data+index:pose->AccessBoneLocalSpace(index);
            if(bone==null)return false;
            ref var v=ref stage.Values[index];
            bone->Rotation.X=v.Rotation.X;bone->Rotation.Y=v.Rotation.Y;
            bone->Rotation.Z=v.Rotation.Z;bone->Rotation.W=v.Rotation.W;
            if(stage.Translate[index])
            {
                bone->Translation.X=v.Offset.X;bone->Translation.Y=v.Offset.Y;bone->Translation.Z=v.Offset.Z;
            }
        }
        pose->GetSyncedPoseModelSpace();
        return true;
    }

    internal void QueueTerrain(Dalamud.Plugin.IDalamudPluginInterface pi,IDataManager data,TerrainOptions options,
        nint actor,uint zone,float dt,bool allowed)
    {
        lock(gate)
        {
            if(disposed||faulted)return;
            try{Terrain.Frame(pi,data,options,actor,zone,dt,allowed&&Available);}
            catch(Exception e){Terrain.Fault(e);}
        }
    }

    public void Dispose()
    {
        lock(gate) { disposed=true; active=false; queued=default; }
        hook?.Dispose();Terrain.Stop();
    }
}
