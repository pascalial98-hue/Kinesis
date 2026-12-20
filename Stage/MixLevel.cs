namespace Kinesis;

// Each of the three performances contains a single mixed effects / character
// track. A muted component cannot be split out at runtime. The stricter gate wins.
internal readonly record struct MixLevel(
    bool Known,bool Foreground,bool BackgroundMaster,bool BackgroundFx,bool BackgroundVoice,
    bool Disabled,bool MasterOff,bool FxOff,bool VoiceOff,uint Master,uint Fx,uint Voice)
{
    internal bool BackgroundAllowed=>BackgroundMaster && BackgroundFx && BackgroundVoice;
    internal float Level(int slider)
    {
        if(!Known || Disabled || MasterOff || FxOff || VoiceOff || (!Foreground && !BackgroundAllowed) ||
           Master>100 || Fx>100 || Voice>100 || slider<=0)return 0;
        return Math.Min(slider,100)*.01f*(Master*.01f)*(Math.Min(Fx,Voice)*.01f);
    }
}
