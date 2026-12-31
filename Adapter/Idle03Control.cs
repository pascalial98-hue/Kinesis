using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Character=FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace Kinesis;

public sealed unsafe partial class Plugin
{
    private readonly Idle03Share share;
    private readonly Idle03Gate shareGate=new();
    private nint sharePlayer;
    private uint shareEntity;
    private int shareBody;
    private byte? priorStanding;
    private byte lastRequestedSlot;
    private long poseRequested;
    private const EmoteController.PoseType Standing=EmoteController.PoseType.Idle;
    private static readonly string[] RegisteredSlot=["","01 已注册","02 已注册","03 已注册","04 已注册","05 已注册","06 已注册"];
    private static readonly string[] PlayingSlot=["","01 播放中","02 播放中","03 播放中","04 播放中","05 播放中","06 播放中"];
    private bool Idle03Command(string args)
    {
        string command=args.Trim().ToLowerInvariant();
        if(command is not ("ll" or "ll status" or "ll on" or "ll off"))return false;
        if(command is "ll on" or "ll off")
        {
            config.ShareIdle03=command=="ll on";
            Save();
            chat.Print(config.ShareIdle03?"律动 | 已开启"+ShareName+"。"+ShareScope+ShareJoinWarning+ShareLoopWarning+
                "资源可能同步给多个配对方。":"律动 | 已关闭"+ShareName+"。");
        }
        else chat.Print($"律动 | {ShareName} · {bank.Kit.Title} · "+(config.ShareIdle03?ShareLabel:"已关闭")+"。/kinesis ll on 或 off 开关。仅表示本机状态。");
        return true;
    }
    private bool SamePlayer(Character* c)=>c!=null && c->ObjectIndex==0 && sharePlayer==(nint)c && shareEntity==c->EntityId;
    private static bool PoseControllerReady(Character* c)=>
        c->ObjectIndex==0 && (nint)c->EmoteController.OwnerObject==(nint)c && PlayerState.Instance()!=null;

    private void RestoreIdle03(Character* c)
    {
        byte? old=priorStanding;
        priorStanding=null;
        if(old is not byte pose || !SamePlayer(c) || pose==lastRequestedSlot)return;
        try
        {
            var model=c->GetCharacterBase();
            if(!Allowed(c,model,out _) || (int)((Human*)model)->RaceSexId!=shareBody || !PoseControllerReady(c))return;
            var live=GamePhase.Observe(model,shareBody,true);
            if(!live.Valid || !live.HasIdle || live.HasMotion || live.StandingIndex!=lastRequestedSlot)return;
            byte now=PlayerState.Instance()->CurrentPose(Standing);
            if((now==pose || now==lastRequestedSlot) && pose<EmoteController.GetAvailablePoses(Standing))
            {
                c->EmoteController.SetPose(Standing,pose);
                log.Information($"Kinesis LL03 | 请求恢复站姿 {pose}");
            }
        }
        catch(Exception e){log.Warning(e,"Kinesis LL03 | 未恢复站姿");}
    }
    private void EndIdle03()
    {
        share.Close();
        if(priorStanding==null)return;
        try
        {
            if(framework.IsInFrameworkUpdateThread && client.IsLoggedIn && !client.IsGPosing &&
               !condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas] &&
               !condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51] &&
               !condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene] &&
               !condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene78] &&
               objects.LocalPlayer is {} player)RestoreIdle03((Character*)player.Address);
        }
        catch(Exception e){log.Warning(e,"Kinesis LL03 | 卸载时未恢复站姿");}
    }
    private void UpdateIdle03(Character* c,bool logged,bool photo,bool transition)
    {
        if(!config.ShareIdle03 && !share.HasLease && sharePlayer==0)return;
        bool enabled=config.ShareIdle03 && config.Enabled && config.Idle && config.KitChosen && !other;
        bool here=logged && c!=null && !transition && !photo;
        int body=0;
        if(here && enabled)
        {
            var model=c->GetCharacterBase();
            if(c->ObjectIndex==0 && model!=null && model->GetModelType()==CharacterBase.ModelType.Human)
                body=(int)((Human*)model)->RaceSexId;
        }
        bool eligible=Midlander.Supports(body);
        // Keep an existing registration during GPose. Never call SetPose on a clone.
        if(enabled && logged && photo && !transition && share.Mounted && share.Kit==bank.Kit)return;
        bool mounted=share.Mounted;
        if(mounted && (!SamePlayer(c) || eligible && body!=shareBody))
        {
            share.Close();
            mounted=false;
            shareGate.Reset();
            priorStanding=null;
            poseRequested=0;
        }
        // SetPose on our actor can change the local clip without changing
        // the standing preference that remote clients actually observe.
        byte slot=eligible && PoseControllerReady(c)?PlayerState.Instance()->CurrentPose(Standing):(byte)0;
        if(mounted && SamePlayer(c) && slot==0 && lastRequestedSlot==0 && priorStanding==share.Slot)
            slot=share.Slot;
        // Turning off sharing during a temporary neutral hold must still
        // restore the saved pose. Only a real preference change supersedes it.
        if(mounted && eligible && slot!=share.Slot)
        {
            mounted=false;
            priorStanding=null;
            shareGate.Reset();
        }
        if(mounted && share.Kit!=bank.Kit)
        {
            mounted=false;
            poseRequested=0;
            shareGate.Reset();
        }
        share.Tick(eligible,Environment.TickCount64,slot,bank.Kit,body);
        if(!share.Mounted)
        {
            shareBadge=0;
            if(here)RestoreIdle03(c);
            priorStanding=null;
            sharePlayer=0;
            shareGate.Reset();
            ShareLabel=share.HasLease?share.Status:!config.ShareIdle03?"已关闭":!config.Enabled?"已暂停":
                !config.Idle?"待机未开":!config.KitChosen?"等待套组":other?"旧版冲突":
                !here || body==0?"等待角色":!eligible?"体型不支持":share.Status;
            return;
        }
        if(!mounted || !SamePlayer(c))
        {
            sharePlayer=(nint)c;shareEntity=c->EntityId;shareBody=body;priorStanding=null;
            // Keep the previous pose and its velocity for the exit blend.
            if(current.State.Group==Branch.Performance)StopShow();
            shareGate.Reset();
        }
        shareBadge=share.Slot;
        ShareLabel=RegisteredSlot[share.Slot];
    }

    // Called after the ordinary ground / combat / emote checks on the local character.
    private Playback PlayIdle03(Character* c,in Bindings live,float dt,float speed,bool input,Playback ordinary)
    {
        bool moved=input || live.HasMotion || speed>.05f;
        bool quiet=SamePlayer(c) && !kits.Busy && !moved && !live.Blocked && !live.Jump.Known;
        byte slot=share.Slot;
        var actual=live.SharedAt(slot,bank.Kit);
        var cursor=shareGate.Started?shareGate.Follow(actual,quiet,dt):default;
        bool ready=quiet && (live.Valid && live.HasIdle || cursor.Paw);
        bool previousNative=shareGate.Native;
        var action=shareGate.Step(share.Mounted,ready,moved,cursor.Paw,dt,config.IdleSeconds,
            actual.Paw || live.StandingIndex==slot);
        if(action==Idle03Action.Native)
        {
            ShareLabel=PlayingSlot[slot];
            if(!previousNative)
                log.Information($"Kinesis LL03 | 本机连续混合，原生事件，槽时长 {cursor.Length:F3}s，时间 {cursor.ClipSeconds:F3}s，距请求 {(poseRequested==0?-1:Environment.TickCount64-poseRequested)} ms");
            return cursor;
        }
        if(moved)poseRequested=0;
        if(!ready || moved)return ordinary;
        if(previousNative && live.StandingIndex!=slot)priorStanding=null;
        if(action is Idle03Action.Request or Idle03Action.Hold)
        {
            byte target=action==Idle03Action.Request?slot:(byte)0;
            poseRequested=Environment.TickCount64;
            try
            {
                if(PoseControllerReady(c) && EmoteController.GetAvailablePoses(Standing)>slot)
                {
                    byte prior=PlayerState.Instance()->CurrentPose(Standing);
                    if(prior<=6 && priorStanding==null)priorStanding=prior;
                    log.Information($"Kinesis LL03 | 请求 {target:D2}，当前槽 {live.StandingIndex}，原偏好 {prior}，站定 {shareGate.Waited:F3}s / {config.IdleSeconds:F1}s");
                    c->EmoteController.SetPose(Standing,target);
                    lastRequestedSlot=target;
                }
                else log.Information("Kinesis LL03 | 未找到可用站姿控制器，请手动变换姿势");
            }
            catch(Exception e){log.Warning(e,"Kinesis LL03 | 站姿请求失败，可手动切换");}
        }
        if(shareGate.Awaiting)
            ShareLabel=Environment.TickCount64-poseRequested<1800?$"等待 {slot:D2}":live.StandingIndex==slot?$"原版 {slot:D2}":$"请切 {slot:D2}";
        return ordinary;
    }
}
