using System.Diagnostics;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
namespace Kinesis;

public sealed unsafe partial class Plugin
{
    private ThunderVeil veil;
    private long lightningDraw;
    private int lightningSession;
    private bool lightningPhoto;
    private int reportedFlight,reportedPhase;
    private bool reportedPhoto;
    private float pendingGap;

    private bool Covered(Character* actor,CharacterBase* model,bool photo,bool hiddenOnly=false)
    {
        if(actor==null || model==null || (nint)actor->DrawObject!=(nint)model ||
           !current.Aerial.IsThunder || !config.Enabled ||
           !current.Active || actor->ObjectIndex!=(photo?PhotoOwner.Slot:0))return false;
        var target=new VeilTarget((nint)actor,(nint)model,actor->EntityId,actor->ObjectIndex);
        if(hiddenOnly)return veil.PermitsHidden(target,actor->Alpha,current.Aerial);
        return veil.Holds(target,actor->Alpha,current.Aerial) &&
               (actor->Alpha<.0001f || !actor->DrawObject->IsVisible);
    }

    // One line per milestone, never a frame stream or a player identifier.
    private void NoteThunder(in AnimationFrame frame,VeilTarget target,bool recent)
    {
        var f=frame.Aerial;
        if(f.Serial!=reportedFlight || reportedPhoto!=inPhoto)
        {reportedFlight=f.Serial;reportedPhoto=inPhoto;reportedPhase=0;pendingGap=0;}
        float gap=pendingGap;
        pendingGap=inPhoto?0:graph.ThunderGap;
        bool resumed=!inPhoto && gap>=.024f && pendingGap==0 && !f.Exiting && frame.Motion.Moving;
        int phase=f.Exiting?4:f.Age>=4?3:f.Age>=1?2:f.Age>=.16f?1:0;
        if(!resumed && phase<=reportedPhase)return;
        reportedPhase=phase;
        string mark=resumed?"resume":phase switch {1=>"covered",2=>"sustain",3=>"cruise",_=>"return"};
        log.Information($"Kinesis thunder {mark}, session={f.Serial}, photo={inPhoto}, age={f.Age:F3}, mode={f.Thunder}, attached={veil.Owner==target}, draw={recent}, binding={frame.Input.Binding.Gait}, moving={frame.Motion.Moving}, bridged={bridge.Held}, gap={gap*1000:F0}ms, cycle={PerformanceTime.At(frame).Cycle}.");
    }

    // Called on the framework thread. Re-resolve the slot at each write,
    // including cleanup, so an actor removed by a zone change is never used.
    private void ApplyVeil(VeilTarget target,float amount)
    {
        if(!target.Valid)return;
        var manager=GameObjectManager.Instance();
        if(manager==null){veil=default;return;}
        var table=manager->Objects.IndexSorted;
        var obj=target.Slot<table.Length?table[target.Slot].Value:null;
        if(obj==null || (nint)obj!=target.Actor || obj->EntityId!=target.Entity || obj->ObjectIndex!=target.Slot ||
           (target.Slot==0?obj->ObjectKind!=ObjectKind.Pc:obj->ObjectKind is not (ObjectKind.Pc or ObjectKind.Cutscene)) ||
           !obj->IsCharacter())
        {veil=default;return;}
        var actor=(Character*)obj;
        // The scene object's dither methods do not apply to CharacterBase.
        // Character.Alpha is the same 1 = opaque presentation scalar used
        // by the local pose editor. It belongs to the actor, so restore it
        // on redraw even if that same actor has lost its previous model.
        if(amount>0 && ((nint)obj->DrawObject!=target.Model ||
           ((CharacterBase*)obj->DrawObject)->GetModelType()!=CharacterBase.ModelType.Human))amount=0;
        if(veil.Change(target,actor->Alpha,amount,current.Aerial.Serial) is {} value)actor->Alpha=value;
    }
    private void Unveil()
    {
        ApplyVeil(veil.Owner,0);
        veil=default;lightningDraw=0;lightningSession=reportedFlight=reportedPhase=0;
    }
    private void UpdateVeil(in AnimationFrame frame)
    {
        if(!frame.Aerial.IsThunder || !config.Enabled || !frame.Active){if(veil.Owner.Valid)Unveil();return;}
        var target=inPhoto?new VeilTarget(photoRig.Actor,photoRig.Model,photoRig.Entity,PhotoOwner.Slot):
            new VeilTarget(owner,draw,entity,0);
        if(veil.Owner.Valid && target!=veil.Owner)Unveil();
        bool recent=!graphicsFailure && lightningSession==frame.Aerial.Serial && lightningPhoto==inPhoto &&
            lightningDraw!=0 && Stopwatch.GetElapsedTime(lightningDraw).TotalMilliseconds<125;
        float amount=ThunderVeil.Requested(frame,visual.PerformancePose(),inPhoto,recent);
        if(amount>0 || veil.Owner.Valid)ApplyVeil(target,amount);
        NoteThunder(frame,target,recent);
    }
}
