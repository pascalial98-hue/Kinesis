using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using Framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace Kinesis;

// The existing 2.2 ground input and distance callbacks. StrideDrive owns the
// per-frame allowance and the graph owns all pose transitions.
// The game owns motion and collisions. No transform or player position writes.
public sealed unsafe partial class Plugin
{
    private delegate void LocalStrideInput(nint control, float* side, float* ahead, float* turn, byte* strafe, byte* flags, byte additive);
    [return: MarshalAs(UnmanagedType.I1)] private delegate bool InputAllowed(nint control);
    private Hook<LocalStrideInput>? ground;
    // Native ground controller asks how much of this motion to attempt
    // before collision resolution. Never alter its destination or speed.
    private delegate float LocalStrideLimit(nint motor,float distance,nint target);
    private Hook<LocalStrideLimit>? budget;
    private InputAllowed? acceptsMovement, acceptsInput;
    private readonly StrideDrive drive=new();
    private bool broken;
    private nint inputOwner;
    private int groundThread,lastReport,stepLogs=36;
    private string stepStatus="等待本机骨骼";
    private static double Seconds()=>Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;
    private DriveOptions DriveFlags=>new(source.Drive && config.Enabled && config.Transitions && config.Advance,
        config.Turns && config.TurnDelay && (source.Live&LiveSlot.Turns)==0,config.CameraTurns && (source.Live&LiveSlot.Turns)==0,config.WaitFullTurn,
        float.IsFinite(config.AdvanceGain)?Math.Clamp(config.AdvanceGain,0,1):0,
        config.SoftDash && config.Dash && source==MotionProfile.Authored,
        WalkStop:bank.Kit.Rossi && source==MotionProfile.Authored);

    private void InstallGround()
    {
        try
        {
            var f=scanner.ScanText("E8 ?? ?? ?? ?? F3 0F 10 93 E4 01 00 00 0F 57 C9 F3 44 0F 10 05");
            if(f!=scanner.ScanText("48 89 5C 24 08 57 48 83 EC 70 F3 41 0F 10 50 24 49 8B F8 0F 29 74 24 60"))
                throw new InvalidDataException("Unrecognized local ground step");
            budget=interop.HookFromAddress<LocalStrideLimit>(f,Budget);
            budget.Enable();
        }
        catch(Exception ex)
        {
            budget?.Dispose(); budget=null;
            log.Warning(ex,"No verified ground step. Using the visual graph only.");
            broken=true;stepStatus="步幅接口不可用，保持原地动作";return;
        }
        try
        {
            acceptsMovement = Marshal.GetDelegateForFunctionPointer<InputAllowed>(scanner.ScanText("E8 ?? ?? ?? ?? 84 C0 75 10 38 43 3C"));
            acceptsInput = Marshal.GetDelegateForFunctionPointer<InputAllowed>(scanner.ScanText("E8 ?? ?? ?? ?? 84 C0 75 03 88 47 3F"));
            ground = interop.HookFromAddress<LocalStrideInput>(scanner.ScanText("E8 ?? ?? ?? ?? 80 7B 3E 00 48 8D 3D"), Ground);
            ground.Enable();
            stepStatus="等待直行松键或折返";
            log.Information("Kinesis ground adapter ready. Original per-step ceiling, local player only.");
        }
        catch(Exception ex)
        {
            ground?.Dispose();ground=null;budget?.Dispose();budget=null;broken=true;
            log.Warning(ex,"Kinesis ground adapter unavailable. Using visual stops only.");
            stepStatus="仅原地收步，地面移动接口不可用";
        }
    }

    private static bool AnyNewInput(UIInputData* ui)
    {
        // The only keyboard result consumed is a boolean press edge in
        // the game's own input buffer. Nothing is logged or retained.
        if(ui==null || ui->InputData.GamepadInputs.ButtonsPressed!=0 ||
           ui->InputData.UIFilteredCursorInputs.MouseButtonPressedFlags!=0) return true;
        foreach(var state in ui->InputData.KeyboardInputs.KeyState)
            if((state&KeyStateFlags.Pressed)!=0) return true;
        return false;
    }
    private void DropGround()
    {
        inputOwner=0;
        drive.Reset();
    }
    private void StopGround()
    {
        groundThread=0;
        DropGround();
        ground?.Dispose();budget?.Dispose();
    }
    private void AfterGraph(in AnimationFrame frame)
    {
        var opts=DriveFlags;
        if(broken || !opts.Ready || !visual.RecentRig || frame.Cause==Change.Demo)
        {DropGround();return;}
        groundThread=Environment.CurrentManagedThreadId;
        if(ground==null)InstallGround();
        if(broken)return;
        drive.Observe(frame,opts,Seconds());
        if(!drive.Engaged)inputOwner=0;
        var summary=drive.Last;
        if(lastReport==summary.Serial)return;
        lastReport=summary.Serial;
        var a=summary.Travel;
        string type=a.Stop?(a.Gait==Gait.Walk?"步行收步":"疾跑急停"):
            a.Pivot?(a.Gait==Gait.Walk?"步行折返":"疾跑折返"):"双键减速";
        string end=summary.Reason switch {
            EndStep.Complete=>"收住",EndStep.Blocked=>"受阻",EndStep.Timeout=>"超时退出",
            EndStep.Drift=>"方向或步幅改变", EndStep.Unconfirmed=>"未确认步幅",_=>"中止"};
        stepStatus=$"{type} · {end}   前滑 {(a.Peak+a.Prior)*100:F1} cm   {1000*a.Elapsed:F0} ms";
        if(stepLogs<=0)return;
        stepLogs--;
        log.Information($"Kinesis step {a.Mode} {a.Gait} {summary.Reason} peak={a.Peak:F4} prior={a.Prior:F4} net={a.Metres:F4} m at80/160/240={summary.First:F4}/{summary.Middle:F4}/{summary.Last:F4} dt={a.Elapsed:F4} s capped={summary.Reduced}/{summary.Frames} peakAllowance={summary.MaxSpeed:F3} m/s.");
    }
    private Character* VerifiedGround()
    {
        if(disposed || failed || broken || owner==0 || activeFoot==null ||
           !DriveFlags.Ready || !visual.RecentRig || !client.IsLoggedIn || client.IsGPosing ||
           condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
           condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78])
            return null;
        var actor=objects.LocalPlayer is {} local ? (Character*)local.Address : null;
        if(actor==null || (nint)actor!=owner || actor->EntityId!=entity)return null;
        var model=actor->GetCharacterBase();
        if(model==null || (nint)model!=draw || (nint)model->Skeleton!=skel || !Allowed(actor,model,out _))
            return null;
        return actor;
    }

    private float Budget(nint motor,float distance,nint target)
    {
        float native=budget!.Original(motor,distance,target);
        if(disposed || failed || broken || owner==0 || inputOwner==0 ||
           groundThread!=Environment.CurrentManagedThreadId || !drive.Engaged ||
           motor!=(nint)(&((Character*)owner)->MoveController) || target!=motor+0x1C0)
            return native;
        try
        {
            var frame=Framework.Instance();
            if(frame==null || !drive.Pending(frame->FrameCounter))return native;
            if(frame->WindowInactive || VerifiedGround()==null || !float.IsFinite(native) || native<0)
            {DropGround();return native;}
            return drive.Limit(frame->FrameCounter,native);
        }
        catch(Exception ex)
        {
            GroundError(ex);
            return native;
        }
    }
    private void Ground(nint controller,float* side,float* ahead,float* turn,byte* strafe,byte* flags,byte additive)
    {
        ground!.Original(controller,side,ahead,turn,strafe,flags,additive);
        if(additive!=0 || disposed || failed || broken || groundThread!=Environment.CurrentManagedThreadId ||
           !drive.Engaged)return;
        try
        {
            var frame=Framework.Instance();
            var ui=UIInputData.Instance();
            var actor=VerifiedGround();
            if(controller==0 || side==null || ahead==null || turn==null || *turn!=0 ||
               actor==null || frame==null || frame->WindowInactive || ui==null ||
               (inputOwner!=0 && controller!=inputOwner) || !acceptsInput!(controller) ||
               !acceptsMovement!(controller) || InputManager.IsAutoRunning() || Jump(ui))
            {DropGround();return;}
            inputOwner=controller;
            var tick=new GroundTick(frame->FrameCounter,Seconds(),frame->RealFrameDeltaTime,
                new(actor->Position.X,actor->Position.Z),actor->Rotation,ReadStrideKey(),new(*side,*ahead),
                AnyNewInput(ui));
            var decision=drive.Step(tick,DriveFlags);
            if(!decision.Retain)return;
            // The only two output stores. Do not edit a key, turn, flags,
            // native controller, actor transform, speed or timeline.
            *side=decision.Axis.X;
            *ahead=decision.Axis.Y;
        }
        catch(Exception ex){GroundError(ex);}
    }
    private void GroundError(Exception ex)
    {
        broken=true;DropGround();
        stepStatus="地面适配已暂停，保持原地动作";
        log.Error(ex,"Kinesis released the ground adapter after a failure.");
    }
}
