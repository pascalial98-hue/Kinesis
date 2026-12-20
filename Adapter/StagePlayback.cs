using System.Diagnostics;
using System.Numerics;

namespace Kinesis;

public sealed unsafe partial class Plugin
{
    private CueAudio? voice;
    private Task<CueAudio>? warming;
    private bool silent;
    private int loggedCycle,loggedSession;
    private long lastScene;
    private int cueCount;
    private long audioRetryAt;
    private int audioErrors;
    private void StopShow()
    {
        loggedCycle=0;loggedSession=0;cues.Reset();voice?.Stop();lastScene=0;
    }
    private void DisposeShow()
    {
        StopShow();voice?.Dispose();voice=null;
        if(warming is {} task)
        {
            _=task.ContinueWith(t=>{ if(t.IsCompletedSuccessfully)t.Result.Dispose();else _=t.Exception; },TaskScheduler.Default);
            warming=null;
        }
        ReleaseGraphics();
    }

    private void AudioUnavailable(Exception error)
    {
        cues.Suspend();voice?.Dispose();voice=null;silent=true;
        audioErrors=Math.Min(audioErrors+1,5);
        int wait=1<<(audioErrors-1);
        audioRetryAt=Environment.TickCount64+1000L*wait;
        if(audioErrors<=3)log.Warning(error,$"Kinesis local idle audio unavailable. Retrying in {wait}s. Game audio is unchanged.");
    }

    private float PrepareAudio()
    {
        if(silent && Environment.TickCount64<audioRetryAt)return 0;
        try
        {
            float gain=StageGain();
            if(gain<=0)
            {
                voice?.Stop();cues.Suspend();
                return 0;
            }
            if(voice==null && warming==null)warming=Task.Run(()=>new CueAudio());
            if(warming is {IsCompleted:true} ready)
            {
                warming=null;
                voice=ready.GetAwaiter().GetResult();
                log.Information("Kinesis local audio ready.");
            }
            if(voice==null)return 0;
            voice.Gain(gain);silent=false;
            return gain;
        }
        catch(Exception error){AudioUnavailable(error);return 0;}
    }

    private void UpdateShow(in AnimationFrame frame)
    {
        if(!config.Idle || !config.Enabled || frame.State.Group!=Branch.Performance || frame.Input.Input!=StrideKey.None ||
           frame.Input.Jump.Known || frame.Input.AutoRun || frame.Motion.Moving)
        {if(lastScene!=0)StopShow();return;}
        float gain=PrepareAudio();
        var shot=visual.PerformancePose();
        var t=shot.Time;
        if(!t.Valid || t.Serial!=frame.State.Serial || t.Node!=frame.State.Node)
        {
            if(lastScene!=0 && Stopwatch.GetElapsedTime(lastScene).TotalMilliseconds>135)StopShow();
            return;
        }
        lastScene=shot.Stamp;
        if(t.Cycle!=loggedCycle || t.Serial!=loggedSession)
        {
            loggedSession=t.Serial;loggedCycle=t.Cycle;cueCount=0;
            log.Information($"Kinesis idle {t.Node} session={t.Serial} cycle={t.Cycle}, face={visual.FaceReady}.");
        }
        var tick=cues.Read(t,gain>0 && voice!=null);
        try
        {
            if(tick.Stop)voice?.Stop();
            if(tick.Sound>=0)
            {
                voice!.Play(show.Sounds[tick.Sound],tick.SkipBytes,gain);
                audioErrors=0;
                if(tick.Resumed)
                {
                    log.Information($"Kinesis audio resumed session={t.Serial} cycle={t.Cycle} cue={tick.Sound+1} at={t.Frame:F2} skipSamples={tick.SkipBytes/2} level={gain:F4}.");
                    return;
                }
                cueCount++;
            }
            int cue=tick.Sound>=0?tick.Sound:tick.Muted;
            if(cue>=0)
                log.Information($"Kinesis audio cycle={t.Cycle} cue={cue+1} scheduled={show.Sounds[cue].Start} at={t.Frame:F2} dispatched={cueCount}, level={gain:F4}.");
        }
        catch(Exception e){AudioUnavailable(e);}
    }
}
