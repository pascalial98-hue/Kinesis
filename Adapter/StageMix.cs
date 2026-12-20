using Cfg=Dalamud.Game.Config.SystemConfigOption;
using FFXIVClientStructs.FFXIV.Client.System.Framework;

namespace Kinesis;

public sealed unsafe partial class Plugin
{
    private MixLevel mix;
    private bool mixKnown,mixAudible;
    private float StageGain()
    {
        var fw=Framework.Instance();
        MixLevel next=default;
        if(fw!=null && gameConfig.TryGet(Cfg.IsSoundAlways,out uint bg) &&
           gameConfig.TryGet(Cfg.IsSoundSeAlways,out uint bfx) && gameConfig.TryGet(Cfg.IsSoundVoiceAlways,out uint bv) &&
           gameConfig.TryGet(Cfg.IsSoundDisable,out uint system) &&
           gameConfig.TryGet(Cfg.IsSndMaster,out uint masterOff) && gameConfig.TryGet(Cfg.IsSndSe,out uint fxOff) &&
           gameConfig.TryGet(Cfg.IsSndVoice,out uint vOff) && gameConfig.TryGet(Cfg.SoundMaster,out uint master) &&
           gameConfig.TryGet(Cfg.SoundSe,out uint fx) && gameConfig.TryGet(Cfg.SoundVoice,out uint v))
            next=new(true,!fw->WindowInactive,bg==1,bfx==1,bv==1,system!=0,masterOff!=0,fxOff!=0,vOff!=0,master,fx,v);
        float level=next.Level(config.Volume);
        if(!mixKnown || mix.Foreground!=next.Foreground || mix.BackgroundAllowed!=next.BackgroundAllowed ||
           mix.Known!=next.Known || mixAudible!=(level>0))
        {
            mixKnown=true;mixAudible=level>0;
            log.Information($"Kinesis idle mix known={next.Known}, foreground={next.Foreground}, allowBackground={next.BackgroundAllowed}, levels={next.Master}/{next.Fx}/{next.Voice}, mute={next.Disabled}/{next.MasterOff}/{next.FxOff}/{next.VoiceOff}, output={level:F4}.");
        }
        mix=next;
        return level;
    }
}
