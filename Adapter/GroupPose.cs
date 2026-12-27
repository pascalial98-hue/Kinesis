using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Character=FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace Kinesis;

internal static unsafe class PhotoActor
{
    // Validate both slots again in the animation pass. A GPose target may
    // refer to a party member or a prop and is deliberately never consulted.
    internal static bool Matches(PhotoOwner id,GameObject* original,GameObject* copy)=>
        Rejection(id,original,copy)==null;

    private static string? Rejection(PhotoOwner id,GameObject* original,GameObject* copy)
    {
        if(original==null || original->ObjectIndex!=0 || original->ObjectKind!=ObjectKind.Pc)
            return "等待本机角色";
        if(copy==null || original==copy || copy->ObjectIndex!=PhotoOwner.Slot)
            return "等待本机分身";
        if(copy->ObjectKind is not (ObjectKind.Pc or ObjectKind.Cutscene) || !copy->IsCharacter())
            return "等待分身类型";
        if(copy->DrawObject==null || copy->DrawObject==original->DrawObject)
            return "等待独立模型";
        var actor=(Character*)copy;
        if(!id.Accepts(copy->ObjectIndex,original->EntityId,((Character*)original)->ContentId,actor->ContentId))
            return "分身归属不匹配";
        if(actor->Mode is not (CharacterModes.Normal or CharacterModes.None or CharacterModes.AnimLock or CharacterModes.EmoteLoop) ||
            actor->IsWeaponDrawn)return "保留分身原生姿态";
        return null;
    }

    internal static Character* Find(PhotoOwner id,Character* local,out string? reason)
    {
        reason="等待本机角色";
        var manager=GameObjectManager.Instance();
        if(manager==null || !id.Valid || local==null)return null;
        var table=manager->Objects.IndexSorted;
        if(table.Length<=PhotoOwner.Slot || table[0].Value!=(GameObject*)local)return null;
        var clone=table[PhotoOwner.Slot].Value;
        reason=Rejection(id,table[0].Value,clone);
        return reason==null?(Character*)clone:null;
    }

    // Read only the body clock. A blinking eyelid or a hair controller must
    // never restart a character whose movement is paused in GPose.
    internal static PhotoBeat Beat(Character* clone,CharacterBase* model)
    {
        float speed=clone->Timeline.OverallSpeed;
        var result=new PhotoBeat(speed);
        var sk=model->Skeleton;
        if(sk==null || sk->PartialSkeletonCount is 0 or >64 || sk->PartialSkeletons==null)return result;
        ref var list=ref sk->PartialSkeletons[0].AnimationControllersFixed;
        if(list.Count>256)return result;
        float best=0;
        foreach(var item in list)
        {
            var ctrl=item.Value;
            if(ctrl==null || ctrl->HavokAnimationControl==null)continue;
            var h=ctrl->HavokAnimationControl;
            if(!(h->Weight>best && float.IsFinite(h->Weight)))continue;
            var b=h->Binding.ptr;
            if(b==null || b->Animation.ptr==null)continue;
            var candidate=new PhotoBeat(speed,h->LocalTime,b->Animation.ptr->Duration);
            if(!candidate.HasCursor || candidate.Length<.08f)continue;
            result=candidate;best=h->Weight;
        }
        return result;
    }
}

public sealed unsafe partial class Plugin
{
    private readonly record struct PhotoRig(nint Actor,uint Entity,nint Model,nint Skeleton,int Body);
    private PhotoPlayback photo=>visual.Photo;
    private PhotoRig photoRig;
    private PhotoClock photoClock;
    private bool inPhoto,photoPaused,photoBound,photoCold;
    private int photoNotes;
    private long photoEntered,photoWaitingSince,photoPasses;
    private string? photoWait;

    private void EndPhoto()
    {
        visual.ForgetPhoto();
        if(!inPhoto)return;
        inPhoto=false;photoRig=default;photoClock=default;photoWait=null;
        photoBound=photoPaused=photoCold=false;
        Release("已退出集体动作",true);
        log.Information("Kinesis GPose exit. Returned control to the live graph.");
    }

    private void WaitPhoto(string reason)
    {
        if(photoRig!=default)
        {
            visual.Clear(true);StopShow();current=default;
            photoRig=default;photoClock=default;photoBound=photoPaused=false;
        }
        state="集体动作 · 等待";
        if(reason==photoWait || photoNotes<=0)return;
        photoWait=reason;photoNotes--;
        log.Information($"Kinesis GPose waiting: {reason}.");
    }

    private void UpdatePhoto(Character* local,uint zone,float tick,bool blocked)
    {
        if(!inPhoto)
        {
            // No live input owner, footfall permissions or terrain work are
            // carried across this boundary, even for a single render tick.
            photoEntered=Environment.TickCount64;
            Release("进入集体动作",true);
            inPhoto=true;photoNotes=14;
        }
        var id=new PhotoOwner(local!=null?local->EntityId:0,zone);
        if(!id.Valid || blocked){WaitPhoto("等待场景");return;}
        if(!photo.Open)
        {
            photoCold=!photo.Enter(id,photoEntered,config.Idle);
            log.Information($"Kinesis GPose enter kit={bank.Kit.Id}, resume={!photoCold}.");
        }
        if(!photo.ValidFor(id)){WaitPhoto("本机角色已变更");return;}
        var actor=PhotoActor.Find(id,local,out var reason);
        if(actor==null){WaitPhoto(reason??"等待本机分身");return;}
        var model=actor->GetCharacterBase();
        if(model==null || (nint)actor->DrawObject!=(nint)model ||
           (!actor->DrawObject->IsVisible && !Covered(actor,model,true,true)) ||
           model->GetModelType()!=CharacterBase.ModelType.Human || model->Skeleton==null ||
           !Midlander.Supports((int)((Human*)model)->RaceSexId))
        {WaitPhoto("等待分身骨架");return;}
        var sk=model->Skeleton;
        int body=(int)((Human*)model)->RaceSexId;
        var key=new PhotoRig((nint)actor,actor->EntityId,(nint)model,(nint)sk,body);
        if(photoRig!=key)
        {
            // Without a pre-entry frame (for example a plugin reload), only
            // an ordinary native standing pose may start a new idle.
            if(photoCold)
            {
                var live=GamePhase.Observe(model,body,config.Idle);
                if(!live.Valid || !live.HasIdle || live.HasMotion || actor->Timeline.OverallSpeed<=0)
                {WaitPhoto("保留原生动作");return;}
                photoCold=false;
            }
            if(!visual.Start(interop,scanner)){WaitPhoto("动画回调未就绪");return;}
            visual.Clear(true);StopShow();current=default;photoRig=key;
            photoClock=default;photoPaused=photoBound=false;photoWait=null;
            photoWaitingSince=Environment.TickCount64;photoPasses=visual.Passed;
        }
        var q=sk->Transform.Rotation;
        float yaw=MotionMath.YawOf(new(q.X,q.Y,q.Z,q.W),actor->Rotation);
        var input=new FrameInput(tick is >=.00035f and <=.095f?tick:1/60f,
            new(actor->Position.X,actor->Position.Z),actor->Position.Y,sk->Transform.Scale.Z,
            actor->Rotation,yaw,float.NaN,default,StrideKey.None);
        if(!input.Valid){WaitPhoto("等待分身位置");return;}
        var beat=PhotoActor.Beat(actor,model);
        // A fully culled rig may not advance its skeletal cursor. Keep
        // the copy's actual time scale, including explicit GPose pause.
        bool carried=Covered(actor,model,true);
        if(carried && !actor->DrawObject->IsVisible)beat=new(beat.Speed);
        float step=photoClock.Step(beat,tick);
        bool applied=visual.PhotoApplied;
        if(applied && !photoBound)
        {
            photoBound=true;
            log.Information($"Kinesis GPose bound slot={PhotoOwner.Slot}, body={body:D4}, {current.State.Node}, staff={current.Aerial.Active}, cycle={current.Cycle}, frame={PerformanceTime.At(current).Frame:F2}, speed={beat.Speed:F2}, cursor={beat.HasCursor}.");
        }
        // Once per delayed binding. Include no player identifiers or positions.
        if(!applied && !photoBound && photoWaitingSince!=0 && Environment.TickCount64-photoWaitingSince>=900 && photoNotes>0)
        {
            photoNotes--;photoWaitingSince=0;
            log.Information($"Kinesis GPose awaiting first pose: passes={visual.Passed-photoPasses}, rig={visual.RigStatus}, speed={beat.Speed:F2}, cursor={beat.HasCursor}.");
        }
        bool paused=photoClock.Paused;
        if(paused!=photoPaused)
        {
            photoPaused=paused;
            if(paused){voice?.Stop();cues.Suspend();}
            if(photoNotes>0)
            {
                photoNotes--;
                log.Information($"Kinesis GPose pause={paused}, speed={beat.Speed:F2}, cursor={beat.HasCursor}, frame={PerformanceTime.At(current).Frame:F2}.");
            }
        }
        if(applied && paused && step==0 && current.Active && !carried && visual.HoldPhoto(key.Actor,model))
        {
            UpdateSceneProps(current);
            state="集体动作 · 暂停";
            return;
        }
        var frame=photo.Play(input,applied?step:0,PlaybackOptions());
        if(!frame.Active){WaitPhoto("等待动作");return;}
        if(!applied && frame.Tree.JoinSeconds!=0)frame=frame with {Tree=frame.Tree with {JoinSeconds=0}};
        current=frame;
        state="集体动作 · "+(paused?"暂停":Label(frame));
        if(!paused)UpdateShow(frame);else UpdateSceneProps(frame);
        visual.Submit(key.Actor,key.Entity,PhotoOwner.Slot,model,frame,config.Values,body,config.HeightCm,photo:id,covered:Covered(actor,model,true));
    }
}
