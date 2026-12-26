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
    private readonly IPluginLog log;
    private readonly IGameInteropProvider interop;
    private readonly ISigScanner scanner;
    private readonly Configuration config;
    private readonly KitPicker kits;
    private MotionBank bank=>kits.Active.Bank;
    private readonly MotionProfile source=MotionProfile.Authored;
    private AnimationGraph graph=>kits.Active.Graph;
    private readonly PhaseBridge bridge=new();
    private readonly LocalAnimation visual;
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
        IClientState client, ICommandManager commands, IPluginLog log, IGameInteropProvider interop, ISigScanner scanner, IGameConfig gameConfig, IGameGui gui, ITextureProvider textures)
    {
        this.gui=gui;this.gameConfig=gameConfig;
        this.pi=pi; this.data=data; this.framework=framework; this.objects=objects; this.condition=condition;
        this.client=client; this.commands=commands; this.log=log; this.interop=interop; this.scanner=scanner;
        record=new(pi.GetPluginConfigDirectory());
        config=pi.GetPluginConfig() as Configuration ?? new Configuration();
        config.Normalize();
        var kit=Catalog.Resolve(config.Kit);
        kits=new(kit);
        visual=new(bank,show,log);
        if (!commands.AddHandler(Cmd,new CommandInfo(Command) {
            HelpMessage="打开律动设置。可用 on 或 off 启停本机动作。" }))
            throw new InvalidOperationException("命令 /kinesis 已被占用");
        framework.Update += Update;
        LoadPlate(textures);
        pi.UiBuilder.DisableUserUiHide=true;
        pi.UiBuilder.DisableGposeUiHide=true;
        pi.UiBuilder.Draw += Draw;
        pi.UiBuilder.OpenMainUi += Open;
        pi.UiBuilder.OpenConfigUi += Open;
        log.Information($"Kinesis {typeof(Plugin).Assembly.GetName().Version} loaded. Built-in={kit.Id}, idle={config.Idle}, delay={config.IdleSeconds:F1}s, ground={config.Advance}, face={show.Face.Length}, meshes={show.Models.Length}, audio={show.Sounds.Length}.");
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
    private enum VisualMode { Blocked, Ground, Jump }
    private bool Allowed(Character* c,CharacterBase* model,out string reason)=>
        Allowed(c,model,out reason,false)==VisualMode.Ground;
    private VisualMode Allowed(Character* c,CharacterBase* model,out string reason,bool allowVisualJump)
    {
        reason="等待兼容骨架";
        if(c==null || model==null || c->DrawObject==null || (nint)c->DrawObject!=(nint)model ||
           !c->DrawObject->IsVisible || model->GetModelType()!=CharacterBase.ModelType.Human ||
           !Midlander.Supports((int)((Human*)model)->RaceSexId) || model->Skeleton==null) return VisualMode.Blocked;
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
            return allowVisualJump?VisualMode.Jump:VisualMode.Blocked;
        return VisualMode.Ground;
    }

    private void Release(string why,bool modelChanged=false)
    {
        rideSteps.Clear();
        if(record.On)record.Finish(default);
        DropGround();graph.Clear();bridge.Reset();visual.Clear(modelChanged);observing=false;
        state=why;current=default;StopShow();
        if(modelChanged){activeFoot=null;owner=draw=skel=0;entity=0;activeBody=0;}
    }
    private bool loadingKit=>kits.Busy;
    private string? kitNotice;
    private void ChooseKit(string id)
    {
        kitNotice=null;
        kits.Choose(Catalog.Resolve(id));
    }
    private void CommitChoice()
    {
        if(!kits.Busy)return;
        if(!config.Enabled){kits.Cancel();return;}
        try
        {
            if(!kits.Apply(next=>{
                EndPhoto();
                Release("切换套装",true);
                DisposeShow();
                visual.Rebind(next);
            }))return;
        }
        catch(Exception error)
        {
            kitNotice="套装加载失败";
            log.Error(error,"Kinesis kept the current kit.");
            return;
        }
        if(!bank.Kit.Staff)rideSteps.Dispose();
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
        nint ikLocal=0;
        try
        {
            CommitChoice();
            if(!config.Enabled) { EndPhoto();if(state!="已暂停") Release("已暂停",true); return; }
            if(Environment.TickCount64>=nextCheck)
            {
                nextCheck=Environment.TickCount64+1000;
                // Allow up to 24 more transition records per minute during long takes.
                diagnosticBudget=Math.Min(80,diagnosticBudget+.4);
                other=pi.InstalledPlugins.Any(p=>p.IsLoaded && p.InternalName=="SweetPieMotion");
            }
            if(other){EndPhoto();Release("请先停用旧版动作控制器",true);return;}
            if(!client.IsLoggedIn){EndPhoto();Release("等待登录",true);return;}
            bool loading=condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
            var c=objects.LocalPlayer is { } local ? (Character*)local.Address : null;
            if(client.IsGPosing)
            {
                UpdatePhoto(c,client.TerritoryType,(float)fw.UpdateDelta.TotalSeconds,loading ||
                    condition[ConditionFlag.InCombat] || condition[ConditionFlag.Mounted] ||
                    condition[ConditionFlag.RidingPillion] || condition[ConditionFlag.Unconscious]);
                return;
            }
            if(inPhoto)EndPhoto();
            if(loading || condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78])
            { Release("切图或过场",true); return; }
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
            var mode=Allowed(c,model,out var why,jumpEnabled);
            bool jumping=mode==VisualMode.Jump;
            if(mode==VisualMode.Blocked) { Release(why, c==null || model==null); return; }
            int body=(int)((Human*)model)->RaceSexId;
            if(body!=activeBody || owner!=(nint)c || draw!=(nint)model || skel!=(nint)model->Skeleton || entity!=c->EntityId)
            {
                Release("重新识别本机角色",true);
                activeBody=body;owner=(nint)c; draw=(nint)model; skel=(nint)model->Skeleton; entity=c->EntityId;
            }
            if(record.On)record.Finish(visual.Readback(model));
            activeFoot=Foot.Peet;
            var dt=(float)fw.UpdateDelta.TotalSeconds;
            var pos=new Vector2(c->Position.X,c->Position.Z);
            float speed=observing && dt>0?Vector2.Distance(pos,previous)/dt:0;
            observing=true;previous=pos;
            var live=GamePhase.Observe(model,body,config.Idle);
            bool inTransition=jumping || live.Jump.Known || current.State.Group==Branch.Jump;
            if(inTransition)
            {
                DropGround();
                if(jumping || live.Jump.Known || current.State.InAir)ikLocal=0;
            }
            if(!bridge.TryMotion(live,jumping,jumpEnabled,speed,dt,out var binding,out var cue))
            {Release(live.NativeStrafe?"原生横移":live.Blocked?"其他动作":"等待地面步态");return;}
            if(binding.Paw){Release("使用原生站姿");return;}
            var controls=ReadStrideKey(jumpEnabled);
            var input=controls.Visual;
            bool pressedJump=controls.Jump;
            if(pressedJump || controls.AutoRun)DropGround();
            if(input==StrideKey.Other){Release("跳跃或复合转向");return;}
            bool driveInput=drive.Accepts(input,live.NativeStrafe);
            if(!driveInput)DropGround();
            if(!visual.Start(interop,scanner)){Release("保持游戏原动作");return;}
            var q=model->Skeleton->Transform.Rotation;
            float rig=MotionMath.YawOf(new(q.X,q.Y,q.Z,q.W),c->Rotation);
            float view=input.Single() || input.Chord()?GameplayView():float.NaN;
            var inputFrame=new FrameInput(dt,pos,c->Position.Y,model->Skeleton->Transform.Scale.Z,
                c->Rotation,rig,view,binding,input,Travel:inTransition || pressedJump || controls.AutoRun?default:drive.Read(pos,input),Jump:cue,AutoRun:controls.AutoRun);
            var frame=graph.Tick(inputFrame,config.Options(),visual.Support);
            if(!frame.Active)
            {rideSteps.Clear();DropGround();current=default;visual.Clear();StopShow();state="采样";return;}
            if(frame.State.Serial!=current.State.Serial && diagnosticBudget>=1)
            {
                diagnosticBudget--;
                log.Information($"Kinesis graph {current.State.Node} > {frame.State.Node}, {frame.Cause}, {frame.State.Mode}, {frame.State.Gait}, {frame.State.Side}, blend {1000*frame.Tree.JoinSeconds:F0} ms. " +
                    $"Previous={1000*(current.Age+dt):F0} ms, binding={binding.Gait}, moving={frame.Motion.Moving}, directed={input.Direction()}, travel={inputFrame.Travel.Mode}.");
            }
            current=frame;
            state=Label(frame);
            if(!inTransition && !pressedJump && !controls.AutoRun && frame.State.Group!=Branch.Jump &&
               driveInput && source.Drive)AfterGraph(frame);
            else DropGround();
            if(record.Armed && (frame.State.Node==Node.Pivot ||
                frame.State is { Node:Node.Brake,Gait:Gait.Sprint } && frame.Cause==Change.Release))
                record.Start();
            if(record.On)record.Capture(frame);
            if(bank.Kit.Staff)
            {
                if(binding.Gait==Gait.Sprint && frame.Motion.Moving)
                    rideSteps.Prepare(interop,scanner,log);
                rideSteps.Update(owner,frame,frame.Staff.Active?visual.PerformancePose():default,log);
            }
            UpdateShow(frame);
            visual.Submit(owner,entity,c->ObjectIndex,model,frame,config.Values,body,config.HeightCm,record.On,zone:client.TerritoryType);
        }
        catch(Exception e)
        {
            failed=true;Release("本次已暂停，请检查日志",true);
            log.Error(e,"Kinesis paused after a local read or pose failure.");
        }
        finally
        {
            visual.QueueTerrain(pi,data,config.Terrain,ikLocal,ikLocal==0?0:client.TerritoryType,
                (float)fw.UpdateDelta.TotalSeconds,ikLocal!=0 && !failed);
        }
    }

    private string Label(in AnimationFrame frame)
    {
        if(frame.Staff.Active)return frame.Staff.Exiting?"离杖落地":frame.Staff.Age<.42f?"乘杖起飞":"法杖飞行";
        if(bank.Kit.Rest==RestStyle.Repose)
        {
            if(frame.State.Node==Node.PawIntro)return "放松起势";
            if(frame.State.Node==Node.PawHold)return "放松站立";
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
        if(!config.Enabled){EndPhoto();kits.Cancel();kitNotice=null;Release("已暂停",true);rideSteps.Dispose();}
        else if(!config.Idle && !inPhoto && current.State.Group==Branch.Performance)Release("普通站立");
        pi.SavePluginConfig(config);
    }
    private void Open()
    {
        if(panel || disposed)return;
        menu.Open(Presentation());panel=true;
    }
    private void Command(string _,string args)
    {
        var key=args.Trim().ToLowerInvariant();
        if(key is "on" or "off"){config.Enabled=key=="on";Save();}
        else if(panel)ClosePanel();else Open();
    }

    public void Dispose()
    {
        disposed=true;kits.Cancel();ClosePanel();
        framework.Update-=Update;
        commands.RemoveHandler(Cmd);
        pi.UiBuilder.Draw-=Draw;
        pi.UiBuilder.OpenMainUi-=Open;pi.UiBuilder.OpenConfigUi-=Open;
        rideSteps.Dispose();StopGround();record.Close();visual.Dispose();
        DisposeShow();
    }
}
