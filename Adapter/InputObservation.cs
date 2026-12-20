using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using Framework=FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace Kinesis;

// The graph observes the mapped controls before any retained ground axis.
public sealed unsafe partial class Plugin
{
    private static bool Lateral(UIInputData* ui) =>
        ui->IsInputIdDown(InputId.MOVE_LEFT) || ui->IsInputIdDown(InputId.MOVE_RIGHT) ||
        ui->IsInputIdDown(InputId.MOVE_STRIFE_L) || ui->IsInputIdDown(InputId.MOVE_STRIFE_R) ||
        ui->IsInputIdDown(InputId.MOVE_AND_STEER);
    private static bool Jump(UIInputData* ui) =>
        ui->IsInputIdDown(InputId.JUMP) || ui->IsInputIdDown(InputId.PAD_JUMPANDCANCELCAST);
    // No changes to the keyboard state or bindings.
    private static StrideKey ReadStrideKey()=>ReadStrideKey(false).Manual;
    private static ObservedStride ReadStrideKey(bool separateJump)
    {
        var frame=Framework.Instance();
        var ui=UIInputData.Instance();
        if(frame==null || ui==null || frame->WindowInactive)return new(StrideKey.None,false);
        bool pressedJump=Jump(ui);
        if(pressedJump && !separateJump || ui->IsInputIdDown(InputId.MOVE_AND_STEER))return new(StrideKey.Other,pressedJump);
        if(Lateral(ui))return new(StrideKey.Lateral,pressedJump);
        if(InputManager.IsAutoRunning())return new(StrideKey.None,pressedJump,true);
        bool f=ui->IsInputIdDown(InputId.MOVE_FORE),b=ui->IsInputIdDown(InputId.MOVE_BACK);
        if(f && b) return new(StrideKey.Both,pressedJump);
        return new(f?StrideKey.Forward:b?StrideKey.Back:StrideKey.None,pressedJump);
    }

}
