using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace Kinesis;

public sealed unsafe partial class Plugin : IDalamudPlugin
{
    private const string Cmd = "/kinesis";
    private readonly IDalamudPluginInterface pi;
    private readonly IFramework framework;
    private readonly IObjectTable objects;
    private readonly IDataManager data;
    private readonly ICondition condition;
    private readonly IGameConfig gameConfig;
    private readonly IGameGui gui;
    private readonly IClientState client;
    private readonly ICommandManager commands;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly IGameInteropProvider interop;
    private readonly ISigScanner scanner;
    private readonly Configuration config;
    private KitPicker kits=null!;
    private AssetStartup startup=null!;
    private bool prepared,hidePreparation;
    private long preparationStart;
    private KitIssue? startupIssue;
    private MotionBank bank=>kits.Active.Bank;
    private readonly MotionProfile source=MotionProfile.Authored;
    private AnimationGraph graph=>kits.Active.Graph;
    private readonly PhaseBridge bridge=new();
    private readonly IdleContinuity idleContinuity=new();
    private float rawDelta;
    private long nextIdleRepair,nextIdleReset;
    private int quietRepairs,quietResets;
    private LocalAnimation visual=null!;
    private readonly RideFootsteps rideSteps=new();
    private Performance show=>kits.Active.Show;
    private CuePlayer cues=>kits.Active.Cues;
    private long nextCheck;
    private bool other;
    private readonly MotionTrace record;
    private bool panel,disposed,failed,observing;
    private nint owner,draw,skel;
    private uint entity;
    private int activeBody;
    private Foot? activeFoot;
    private string state="等待登录";
    private AnimationFrame current;
    private Vector2 previous;
    private double diagnosticBudget=80;

    public Plugin(IDalamudPluginInterface pi, IFramework framework, IObjectTable objects, ICondition condition, IDataManager data,
        IClientState client, ICommandManager commands, IPluginLog log, IGameInteropProvider interop, ISigScanner scanner, IGameConfig gameConfig, IGameGui gui, ITextureProvider textures,IChatGui chat)
    {
        this.chat=chat;
        this.gui=gui;this.gameConfig=gameConfig;
        this.pi=pi; this.data=data; this.framework=framework; this.objects=objects; this.condition=condition;
        this.client=client; this.commands=commands; this.log=log; this.interop=interop; this.scanner=scanner;
        record=new(pi.GetPluginConfigDirectory());
        config=pi.GetPluginConfig() as Configuration ?? new Configuration();
        config.Normalize();
        share=new(new Idle03Pen(pi,log),static (root,slot,kit,body)=>Task.Run(()=>Idle03Files.Prepare(root,slot,kit,body)));
        if (!commands.AddHandler(Cmd,new CommandInfo(Command) {
            HelpMessage="打开律动设置。用 /kinesis kit 1 或 /kinesis 小刻 切换动作。输入 /kinesis help 查看装备联动与宏用法。" }))
            throw new InvalidOperationException("命令 /kinesis 已被占用");
        BeginPreparation();
        framework.Update += Update;
        LoadPlate(textures);
        pi.UiBuilder.DisableUserUiHide=true;
        pi.UiBuilder.DisableGposeUiHide=true;
        pi.UiBuilder.Draw += Draw;
        pi.UiBuilder.OpenMainUi += Open;
        pi.UiBuilder.OpenConfigUi += Open;
    }

    private void BeginPreparation()
    {
        startup?.Dispose();
        preparationStart=Environment.TickCount64;
        startupIssue=null;hidePreparation=false;
        startup=new(Catalog.Resolve(config.Kit));
    }

    private void CompletePreparation()
    {
        if(startupIssue!=null || !startup.Done)return;
        var kit=Catalog.Resolve(config.Kit);
        try
        {
            var ready=startup.Result;
            kits=ready.Kits;
            visual=new(bank,show,log);
            prepared=true;
            log.Information($"Kinesis {typeof(Plugin).Assembly.GetName().Version} loaded. Built-in={kit.Id}, idle={config.Idle}, delay={config.IdleSeconds:F1}s, ground={config.Advance}, face={show.Face.Length}, meshes={show.Models.Length}, audio={show.Sounds.Length}. cache={(ready.Pack.Reused?"warm":"rebuilt")} {Environment.TickCount64-preparationStart} ms");
        }
        catch(Exception e)
        {
            startupIssue=KitIssue.Create("K07",e,typeof(IFramework).Assembly.GetName().Version,
                kit,null,false,false,Environment.TickCount64-preparationStart,"startup",
                startup.Progress.Step.ToString(),default,default);
            log.Error(e,"Kinesis asset preparation failed. Native movement retained.");
            hidePreparation=false;
        }
    }

    // Read only the active gameplay view. A cutscene, alternate camera
    // or vertical view has no reliable horizontal steering reference.
    private static float GameplayView()
    {
        var scene=CameraManager.Instance();
        var control=FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager.Instance();
        if(scene==null || control==null || control->Camera==null || scene->CurrentCamera==null)
            return float.NaN;
        var camera=control->Camera;
        if(camera->IsEventCameraAutoControl || control->GetActiveCamera()!=camera ||
           scene->CurrentCamera!=&((FFXIVClientStructs.FFXIV.Client.Game.CameraBase*)camera)->SceneCamera)
            return float.NaN;
        Vector3 ray=(Vector3)scene->CurrentCamera->LookAtVector-(Vector3)scene->CurrentCamera->Position;
        return ray.X*ray.X+ray.Z*ray.Z is >.00004f and <1000000f ? MathF.Atan2(ray.X,ray.Z):float.NaN;
    }
    private enum VisualMode { Blocked, Ground, Jump, Missing }
    private bool Allowed(Character* c,CharacterBase* model,out string reason)=>
        Allowed(c,model,out reason,false)==VisualMode.Ground;
    private VisualMode Allowed(Character* c,CharacterBase* model,out string reason,bool allowVisualJump,bool allowCover=false)
    {
        reason="等待兼容骨架";
        if(c==null)return VisualMode.Blocked;
        bool missing=model==null || c->DrawObject==null;
        if(!missing)
        {
            if((nint)c->DrawObject!=(nint)model || model->GetModelType()!=CharacterBase.ModelType.Human ||
               !Midlander.Supports((int)((Human*)model)->RaceSexId))return VisualMode.Blocked;
            missing=model->Skeleton==null || (!c->DrawObject->IsVisible && !(allowCover && Covered(c,model,false,true)));
        }
        if(missing && !allowCover)return VisualMode.Blocked;
        reason="战斗、拔刀、施法或表演中";
        if(c->IsWeaponDrawn || condition[ConditionFlag.InCombat] || condition[ConditionFlag.Casting] ||
           c->Mode!=CharacterModes.Normal) return VisualMode.Blocked;
        reason="非地面步态";
        if(c->MoveController.MovementState!=MovementStateOptions.Normal || c->MoveController.IsSwimming ||
           condition[ConditionFlag.Mounted] || condition[ConditionFlag.InFlight] ||
           condition[ConditionFlag.Unconscious] || condition[ConditionFlag.OccupiedInCutSceneEvent] ||
           condition[ConditionFlag.RidingPillion] || condition[ConditionFlag.Mounting] ||
           condition[ConditionFlag.MountOrOrnamentTransition] || condition[ConditionFlag.Diving] ||
           condition[ConditionFlag.Swimming])return VisualMode.Blocked;
        if(condition[ConditionFlag.Jumping] || condition[ConditionFlag.Jumping61] || c->IsJumping())
            return allowVisualJump && !missing?VisualMode.Jump:VisualMode.Blocked;
        return missing?VisualMode.Missing:VisualMode.Ground;
    }

    private void IdleNote(string reason,bool repair=false,float gap=0)
    {
        if(!IdleContinuity.Standing(current.State.Node) || inPhoto)return;
        long now=Environment.TickCount64;
        int quiet;
        if(repair)
        {
            if(now<nextIdleRepair){quietRepairs++;return;}
            nextIdleRepair=now+5000;
            quiet=quietRepairs;quietRepairs=0;
        }
        else
        {
            if(now<nextIdleReset){quietResets++;return;}
            nextIdleReset=now+1000;
            quiet=quietResets;quietResets=0;
        }
        log.Information($"Kinesis idle {(repair?"keep":"reset")} reason={reason}, step={updateStep}, dtMs={rawDelta*1000:F1}, gapMs={gap*1000:F1}, kit={bank.Kit.Id}, body={activeBody:D4}, node={current.State.Node}, session={current.State.Serial}, cycle={current.Cycle}, age={current.Age:F3}, shared={share.Mounted}, suppressed={quiet}.");
    }

    private void Release(string why,bool modelChanged=false,string? cause=null,float gap=0)
    {
        IdleNote(cause??why,gap:gap);
        idleContinuity.Reset();
        shareGate.PauseCountdown();
        if(current.Aerial.IsThunder)
            log.Information($"Kinesis thunder release, session={current.Aerial.Serial}, age={current.Aerial.Age:F3}, reason={why}, held={veil.Owner.Valid}.");
        rideSteps.Clear();
        if(record.On)record.Finish(default);
        DropGround();graph.Clear();bridge.Reset();visual.Clear(modelChanged);observing=false;
        state=why;current=default;StopShow();
        if(modelChanged){activeFoot=null;owner=draw=skel=0;entity=0;activeBody=0;}
    }
    private bool loadingKit=>!prepared || !failed && kits.Busy;
    private KitIssue? issue,equipmentIssue;
    private MotionKit? requestTarget;
    private long requestStarted;
    private string updateStep="start";
    private void CancelChoice()
    {
        kits.Cancel();
        gearRequest=false;
        requestTarget=null;
    }
    private void ReportIssue(string code,Exception? error)
    {
        issue=KitIssue.Create(code,error,typeof(IFramework).Assembly.GetName().Version,
            bank.Kit,requestTarget,gearRequest,CurrentGearset>0,
            requestTarget==null?0:Math.Max(0,Environment.TickCount64-requestStarted),
            kits.WorkerState,updateStep,current.State.Node,current.State.Gait,
            typeof(CharacterBase).Assembly.GetName().Version,BodyControllers.Signature);
    }
    private void CheckKitTimeout(long now)
    {
        // Prefer a completed job even after a long frame. Never bind an
        // obsolete request after an equipment change or an expired wait.
        if(!kits.Busy || now-requestStarted<15000)return;
        bool waiting=gearRequest && CurrentGearset==0;
        ReportIssue(waiting?"K05":"K04",null);
        CancelChoice();
        log.Warning(issue!.Report);
    }
    private void ChooseKit(string id)
    {
        if(Gearsets.Lookup(id) is {} kit)SelectKit(kit,false);
    }
    private void CommitChoice()
    {
        if(!kits.Busy)return;
        if(!config.Enabled || failed){CancelChoice();return;}
        try
        {
            if(!kits.Apply(next=>{
                updateStep="bind";
                EndPhoto();
                Release("切换套装",true);
                DisposeShow();
                visual.Rebind(next);
            }))return;
        }
        catch(Exception error)
        {
            ReportIssue("K02",error);
            CancelChoice();
            log.Error(error,"Kinesis kept the current kit.");
            return;
        }
        gearRequest=false;
        requestTarget=null;
        if(!bank.Kit.HasAerial)rideSteps.Dispose();
        graphicsFailure=probeLogged=silent=false;
        drewSession=drewCycle=seenLayers=audioErrors=0;
        audioRetryAt=0;
        config.Kit=bank.Kit.Id;config.KitChosen=true;
        Save();savePending=false;
        log.Information($"Kinesis kit active={bank.Kit.Id}, trim={config.HeightCm:F1} cm.");
    }

    private void Update(IFramework fw)
    {
        if(disposed || failed) return;
        if(!prepared){CompletePreparation();return;}
        nint ikLocal=0;
        try
        {
            rawDelta=(float)fw.UpdateDelta.TotalSeconds;
            updateStep="player";
            bool logged=client.IsLoggedIn;
            bool photo=logged && client.IsGPosing;
            bool loading=logged && (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]);
            bool cutscene=logged && (condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78]);
            var c=logged && objects.LocalPlayer is { } local ? (Character*)local.Address : null;
            updateStep="equipment";
            WatchGearsets(logged,!photo && !loading && !cutscene?c:null);
            if(kits.Busy)
            {
                updateStep="switch";
                if(!gearRequest || gearReady && CurrentGearset>0)CommitChoice();
                CheckKitTimeout(Environment.TickCount64);
            }
            updateStep="conditions";
            UpdateIdle03(c,logged,photo,loading || cutscene);
            if(!config.Enabled) { EndPhoto();if(state!="已暂停") Release("已暂停",true); return; }
            if(Environment.TickCount64>=nextCheck)
            {
                nextCheck=Environment.TickCount64+1000;
                // Allow up to 24 more transition records per minute during long takes.
                diagnosticBudget=Math.Min(80,diagnosticBudget+.4);
                other=pi.InstalledPlugins.Any(p=>p.IsLoaded && p.InternalName=="SweetPieMotion");
            }
            if(other){EndPhoto();Release("请先停用旧版动作控制器",true);return;}
            if(!logged){EndPhoto();Release("等待登录",true);return;}
            if(photo)
            {
                updateStep="gpose";
                UpdatePhoto(c,client.TerritoryType,rawDelta,loading ||
                    condition[ConditionFlag.InCombat] || condition[ConditionFlag.Mounted] ||
                    condition[ConditionFlag.RidingPillion] || condition[ConditionFlag.Unconscious]);
                return;
            }
            if(inPhoto)EndPhoto();
            if(loading || cutscene)
            { Release("切图或过场",true); return; }
            updateStep="rig";
            var model=c==null ? null : c->GetCharacterBase();
            if(c!=null && model!=null && config.Terrain.Body && (config.Terrain.Ik||config.Terrain.Stairs)
                && !condition[ConditionFlag.InCombat] && !condition[ConditionFlag.Casting]
                && !condition[ConditionFlag.Unconscious] && !condition[ConditionFlag.OccupiedInCutSceneEvent]
                && !condition[ConditionFlag.Mounted] && !condition[ConditionFlag.RidingPillion]
                && !condition[ConditionFlag.Mounting] && !condition[ConditionFlag.MountOrOrnamentTransition]
                && !condition[ConditionFlag.Jumping] && !condition[ConditionFlag.Jumping61]
                && !condition[ConditionFlag.InFlight] && !condition[ConditionFlag.Diving] && !condition[ConditionFlag.Swimming]
                && visual.Start(interop,scanner))ikLocal=(nint)c;
            bool jumpEnabled=config.JumpMotion && config.Transitions && source==MotionProfile.Authored;
            var mode=Allowed(c,model,out var why,jumpEnabled,allowCover:true);
            bool jumping=mode==VisualMode.Jump;
            if(mode==VisualMode.Blocked) { Release(why, c==null || model==null); return; }
            var controls=ReadStrideKey(jumpEnabled);
            var pos=new Vector2(c->Position.X,c->Position.Z);
            bool localIdle=config.Idle && !share.Mounted && observing;
            if(mode==VisualMode.Missing)
            {
                ikLocal=0;
                // Retain only the logical clock. No queued pose, old rig or prop
                // may be applied while the live drawing object is unavailable.
                bool same=owner==(nint)c && entity==c->EntityId &&
                    (model==null || draw==(nint)model && (model->Skeleton==null || skel==(nint)model->Skeleton));
                float drift=Vector2.Distance(pos,previous);
                var hold=idleContinuity.Plan(current,default,controls,rawDelta,drift/rawDelta,
                    localIdle && same && drift<=.002f && MathF.Abs(c->Position.Y-current.Input.Height)<.01f,hidden:true);
                if(hold.Kind==IdleRepair.Hidden)
                {
                    IdleNote("rig-gap",true,hold.Gap);
                    rideSteps.Clear();DropGround();visual.Clear(true);StopShow();
                    return;
                }
                Release("等待兼容骨架",true,hold.Kind==IdleRepair.Timeout?"rig-timeout":"rig-unavailable",hold.Gap);
                return;
            }
            int body=(int)((Human*)model)->RaceSexId;
            if(body!=activeBody || owner!=(nint)c || draw!=(nint)model || skel!=(nint)model->Skeleton || entity!=c->EntityId)
            {
                Release("重新识别本机角色",true,owner!=(nint)c || entity!=c->EntityId?"actor-changed":
                    activeBody!=body?"body-changed":draw!=(nint)model?"model-changed":"skeleton-changed");
                localIdle=false;
                activeBody=body;owner=(nint)c; draw=(nint)model; skel=(nint)model->Skeleton; entity=c->EntityId;
            }
            if(record.On)record.Finish(visual.Readback(model));
            activeFoot=Foot.Peet;
            float distance=observing?Vector2.Distance(pos,previous):0;
            float speed=rawDelta>0?distance/rawDelta:0;
            observing=true;previous=pos;
            updateStep="phase";
            var live=GamePhase.Observe(model,body,config.Idle);
            bool inTransition=jumping || live.Jump.Known || current.State.Group==Branch.Jump;
            if(inTransition)
            {
                DropGround();
                if(jumping || live.Jump.Known || current.State.InAir)ikLocal=0;
            }
            var step=idleContinuity.Plan(current,live,controls,rawDelta,speed,
                localIdle && !inTransition && distance<=.002f &&
                (!current.Active || MathF.Abs(c->Position.Y-current.Input.Height)<.01f));
            float dt=step.Delta;
            if(step.Kind==IdleRepair.Timeout)
            {
                Release("等待地面步态",cause:"binding-timeout",gap:step.Gap);
                return;
            }
            if(!step.Resolve(bridge,current,live,jumping,jumpEnabled,speed,out var binding,out var cue,
                coveredThunder:Covered(c,model,false),pendingIdle03:share.Mounted && shareGate.Awaiting &&
                    !inTransition && Environment.TickCount64-poseRequested is >=0 and <=180))
            {
                string reason=live.Blocked?"blocked-animation":rawDelta is not (>=.00035f and <=.095f)?"frame-delta":
                    inTransition?"jump-phase":!live.Valid?"no-binding":"phase-rejected";
                if(IdleContinuity.Standing(current.State.Node))
                    reason+=$" idle={live.HasIdle} move={live.HasMotion} input={controls.Visual} jump={inTransition} speed={speed:F3}";
                Release(live.NativeStrafe?"原生横移":live.Blocked?"其他动作":"等待地面步态",cause:reason);
                return;
            }
            if(binding.Paw){Release("使用原生站姿");return;}
            var input=controls.Visual;
            bool pressedJump=controls.Jump;
            if(pressedJump || controls.AutoRun)DropGround();
            if(input==StrideKey.Other){Release("跳跃或复合转向");return;}
            if(share.Mounted)
                binding=PlayIdle03(c,live,dt,speed,inTransition || pressedJump || controls.AutoRun || input!=StrideKey.None,binding);
            bool driveInput=drive.Accepts(input,live.NativeStrafe);
            if(!driveInput || step.Kind!=IdleRepair.None)DropGround();
            if(!visual.Start(interop,scanner)){Release("保持游戏原动作");return;}
            var q=model->Skeleton->Transform.Rotation;
            float rig=MotionMath.YawOf(new(q.X,q.Y,q.Z,q.W),c->Rotation);
            float view=input.Single() || input.Chord()?GameplayView():float.NaN;
            var inputFrame=new FrameInput(dt,pos,c->Position.Y,model->Skeleton->Transform.Scale.Z,
                c->Rotation,rig,view,binding,input,Travel:inTransition || pressedJump || controls.AutoRun || step.Kind!=IdleRepair.None?default:drive.Read(pos,input),Jump:cue,AutoRun:controls.AutoRun);
            updateStep="motion";
            var frame=step.Tick(graph,inputFrame,PlaybackOptions(),visual.Support);
            if(!frame.Active)
            {
                IdleNote(!inputFrame.Valid?"invalid-sample":"trajectory-discontinuity");
                idleContinuity.Reset();
                if(current.Aerial.IsThunder)Release("地面动作采样中断");
                else{rideSteps.Clear();DropGround();current=default;visual.Clear();StopShow();state="采样";}
                return;
            }
            if(step.Kind!=IdleRepair.None)IdleNote(step.Kind==IdleRepair.Empty?"binding-gap":"long-frame",true,step.Gap);
            if(frame.State.Serial!=current.State.Serial && diagnosticBudget>=1)
            {
                diagnosticBudget--;
                log.Information($"Kinesis graph {current.State.Node} > {frame.State.Node}, {frame.Cause}, {frame.State.Mode}, {frame.State.Gait}, {frame.State.Side}, blend {1000*frame.Tree.JoinSeconds:F0} ms. " +
                    $"Previous={1000*(current.Age+dt):F0} ms, binding={binding.Gait}, moving={frame.Motion.Moving}, directed={input.Direction()}, travel={inputFrame.Travel.Mode}.");
            }
            current=frame;
            state=Label(frame);
            if(step.Kind==IdleRepair.None && !frame.Aerial.IsThunder && !inTransition && !pressedJump && !controls.AutoRun && frame.State.Group!=Branch.Jump &&
               driveInput && source.Drive)AfterGraph(frame);
            else DropGround();
            if(record.Armed && (frame.State.Node==Node.Pivot ||
                frame.State is { Node:Node.Brake,Gait:Gait.Sprint } && frame.Cause==Change.Release))
                record.Start();
            if(record.On)record.Capture(frame);
            if(bank.Kit.HasAerial)
            {
                if(binding.Gait==Gait.Sprint && frame.Motion.Moving)
                    rideSteps.Prepare(interop,scanner,log);
                rideSteps.Update(owner,frame,frame.Aerial.Active?visual.PerformancePose():default,log);
            }
            updateStep="performance";
            UpdateShow(frame);
            updateStep="pose";
            visual.Submit(owner,entity,c->ObjectIndex,model,frame,config.Values,body,config.HeightCm,record.On,
                zone:client.TerritoryType,covered:Covered(c,model,false),
                staff:show.HasStaff && frame.Aerial.Active && propSession!=null ? propSession.ArmStaff() : default);
        }
        catch(Exception e)
        {
            failed=true;
            share.Close();
            ReportIssue(e is MissingMemberException or TypeLoadException?"K06":"K01",e);
            CancelChoice();
            log.Error(e,"Kinesis paused after a local read or pose failure.");
            Release("本次已暂停，请检查日志",true);
        }
        finally
        {
            visual.QueueTerrain(pi,data,config.Terrain,ikLocal,ikLocal==0?0:client.TerritoryType,
                rawDelta,ikLocal!=0 && !failed);
        }
    }

    private string Label(in AnimationFrame frame)
    {
        if(frame.Aerial.IsThunder)return frame.Aerial.Exiting?"化雷 · 落地":frame.Aerial.Age<ThunderClock.Vanish?"化雷 · 起势":"化雷疾行";
        if(frame.Aerial.Active)return frame.Aerial.Exiting?"离杖落地":frame.Aerial.Age<.42f?"乘杖起飞":"法杖飞行";
        if(frame.Tree.Skip.Active)return frame.State.Gait==Gait.Walk?"步行 · 跳步":"慢跑 · 跳步";
        if(bank.Kit.Rest==RestStyle.Repose)
        {
            if(frame.State.Node==Node.PawIntro)return "放松起势";
            if(frame.State.Node==Node.PawHold)return "放松站立";
            if(bank.Kit.Rossi && frame.State.Node==Node.Story)return (frame.Tree.Action.Seconds*60) switch
            {
                >=480 and <1230=>"旋刀",>=1710 and <2300=>"待机演出 02",
                _=>"放松待机"
            };
            if(bank.Kit.Thunder && frame.State.Node==Node.Story)return (frame.Tree.Action.Seconds*60) switch
            {
                >=540 and <1904=>"天师仪 · 投影",>=2444 and <4289=>"抱小兽 · 悬坐",
                >=4829 and <5899=>"驻足回望",_=>"放松待机"
            };
            if(frame.State.Node==Node.Story)return (frame.Tree.Action.Seconds*60) switch
            {
                >=520 and <980=>"待机演出 01",>=1630 and <3108=>"待机演出 02",
                _=>"放松待机"
            };
        }
        return BaseLabel(frame);
    }
    private static string BaseLabel(in AnimationFrame frame)=>frame.State.Node switch
    {
        Node.Takeoff=>"跃起 · "+GaitName(frame.State.Gait),Node.Fall=>"滞空",
        Node.Land=>(frame.Tree.Basis.Low.Clip?.Name.StartsWith("heavy_",StringComparison.Ordinal)==true?"重落地 · ":"落地 · ")+GaitName(frame.State.Gait),
        Node.Idle=>"站立",Node.PawHold=>"抬爪",Node.PawIntro=>"抬爪起势",
        Node.Pivot=>frame.State.Mode==PivotMode.Keys && frame.Input.Input.SideKey()?GaitName(frame.State.Gait)+" · 左右折返":
            frame.State.Mode==PivotMode.Keys?"换键折返":"大角度变向",
        Node.TurnStand=>"原地转身",Node.TurnStart=>"转身起步",Node.Brake=>"收步",
        Node.Dash=>"疾跑前冲",Node.Start=>"起步",Node.Downshift=>"减速",
        Node.Stride=>GaitName(frame.State.Gait),
        Node.Story=>frame.Tree.Action.Seconds switch
        {
            >=12 and <1250/60f=>"张望",>=2690/60f and <3806/60f=>"罐头",
            >=4706/60f and <5790/60f=>"开罐",_=>"抬爪待机"
        },
        _=>"等待"
    };
    private static string GaitName(Gait g) => g switch
    { Gait.Walk=>"步行", Gait.Run=>"慢跑", Gait.Sprint=>"疾跑", _=>"站立" };
    private void Save()
    {
        config.Normalize();
        if(!DriveFlags.Ready)DropGround();
        if(!config.Enabled){EndPhoto();CancelChoice();Release("已暂停",true);rideSteps.Dispose();}
        else if(!config.Idle && !inPhoto && current.State.Group==Branch.Performance)Release("普通站立");
        pi.SavePluginConfig(config);
    }
    private void Open()
    {
        if(disposed)return;
        if(panel){folded=false;return;}
        menu.Open(Presentation());panel=true;
    }
    private void Command(string _,string args)
    {
        if(!prepared)
        {
            var cmd=KitCommand.Parse(args);
            if(cmd.Action==KitAction.Panel)
            {
                if(panel){ClosePanel();hidePreparation=true;}
                else{hidePreparation=false;Open();}
            }
            else if(cmd.Action is KitAction.On or KitAction.Off)
            {
                config.Enabled=cmd.Action==KitAction.On;
                pi.SavePluginConfig(config);
            }
            else chat.Print(startupIssue==null?$"律动 | 正在准备动作资源 {startup.Progress.Percent}%，请稍后重试。":"律动 | 资源准备失败，输入 /kinesis 重试。");
            return;
        }
        if(Idle03Command(args))return;
        ExecuteKitCommand(KitCommand.Parse(args));
    }

    public void Dispose()
    {
        disposed=true;ClosePanel();
        framework.Update-=Update;
        EndIdle03();
        commands.RemoveHandler(Cmd);
        pi.UiBuilder.Draw-=Draw;
        pi.UiBuilder.OpenMainUi-=Open;pi.UiBuilder.OpenConfigUi-=Open;
        record.Close();
        try
        {
            if(prepared)
            {
                kits.Cancel();
                rideSteps.Dispose();StopGround();visual.Dispose();
                DisposeShow();
            }
        }
        finally{startup.Dispose();}
    }
}
