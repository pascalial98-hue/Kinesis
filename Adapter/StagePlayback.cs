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
    private PropSession? propSession;
    private PropHost? propHost;
    private Settings PlaybackOptions()=>config.Options() with
    {AutoPaw=config.Idle && (inPhoto || !share.Mounted),
     ThunderEnabled=config.ThunderEnabled && !graphicsFailure};
    private void UpdateSceneProps(in AnimationFrame frame)
    {
        if(show.HasThunder){UpdateVeil(frame);return;}
        if(!frame.Active || !config.Enabled || frame.Input.Jump.Known){propSession?.Stop();return;}
        bool warm=show.HasStaff && !frame.Aerial.Active && frame.Input.Binding.Gait==Gait.Sprint &&
            frame.Motion.MovingFor>=1 && frame.State.Node==Node.Stride && !frame.Input.Travel.Stop;
        bool idle=!frame.Input.Binding.Paw && (bank.Kit==Catalog.First || show.Dagger!=null) && config.Idle && frame.State.Node==Node.Story &&
            frame.State.Group==Branch.Performance && frame.Input.Input==StrideKey.None &&
            !frame.Input.AutoRun && !frame.Motion.Moving;
        if(!warm && !idle && !(frame.Aerial.Active && frame.Aerial.Opacity>.002f))
        {propSession?.Stop();return;}
        propHost??=new(pi,log,show);
        propSession??=new(propHost,show);
        if(warm){propSession.Warm();return;}
        var shot=visual.PerformancePose();
        if(!shot.Time.Matches(frame) || shot.Photo!=inPhoto || idle && shot.Time.Cycle!=frame.Cycle)
        {propSession.Stop();return;}
        propSession.Tick(shot,Environment.TickCount64,idle?PerformanceTime.At(frame):default);
    }
    private void StopShow()
    {
        Unveil();propSession?.Stop();
        loggedCycle=0;loggedSession=0;cues.Reset();voice?.Stop();lastScene=0;
    }
    private void DisposeShow()
    {
        StopShow();propSession=null;propHost?.Dispose();propHost=null;
        voice?.Dispose();voice=null;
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

    private float PrepareAudio(float envelope=1)
    {
        if(silent && Environment.TickCount64<audioRetryAt)return 0;
        try
        {
            float gain=StageGain()*envelope;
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
        if(frame.Input.Binding.Paw)
        {
            if(lastScene!=0 || loggedSession!=0)StopShow();
            return;
        }
        UpdateSceneProps(frame);
        bool flying=frame.Aerial.Active;
        if(!config.Enabled || frame.Input.Jump.Known ||
           (!flying && (!config.Idle || frame.State.Group!=Branch.Performance || frame.Input.Input!=StrideKey.None ||
            frame.Input.AutoRun || frame.Motion.Moving)))
        {if(lastScene!=0)StopShow();return;}
        // Gilberta has no idle voice. Flight effects have their own timing
        // and follow the same game and foreground gates as local performances.
        float gain=flying?PrepareAudio(frame.Aerial.Volume):show.HasStaff?0:PrepareAudio();
        var shot=visual.PerformancePose();
        var t=shot.Time;
        if(!t.Matches(frame))
        {
            if(lastScene!=0 && Stopwatch.GetElapsedTime(lastScene).TotalMilliseconds>135)StopShow();
            return;
        }
        lastScene=shot.Stamp;
        if(t.Cycle!=loggedCycle || t.Serial!=loggedSession)
        {
            loggedSession=t.Serial;loggedCycle=t.Cycle;cueCount=0;
            log.Information($"Kinesis stage {t.Node} aerial={flying} thunder={t.Aerial.Thunder} session={t.Serial} cycle={t.Cycle}, face={visual.FaceReady}.");
        }
        var tick=cues.Read(t,gain>0 && voice!=null);
        try
        {
            if(tick.Stop)voice?.Stop();
            if(tick.Sound>=0)
            {
                var bed=show.HasThunder && tick.Sound is 2 or 3?show.Sounds[3]:null;
                voice!.Play(show.Sounds[tick.Sound],tick.SkipBytes,gain,bed);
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
