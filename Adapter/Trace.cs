using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Kinesis;

// No global coordinates, absolute facing, addresses, button codes or identities.
// Compare raw model-space data without requesting a sync on the framework tick.
internal readonly record struct BodyRead(Quaternion Waist,Quaternion Left,Quaternion Right,
    float Height,float Head,float FootL,float FootR,float HipsYaw,float HeadYaw)
{
    internal bool Valid => Waist.LengthSquared() is >.80f and <1.2f;
    internal static float Deg(Quaternion a,Quaternion b)
    {
        float l=a.LengthSquared()*b.LengthSquared();
        return !(l is >.60f and <1.50f)?-1:
            MathF.Acos(Math.Clamp(Math.Abs(Quaternion.Dot(a,b))/MathF.Sqrt(l),0,1))*114.59156f;
    }
    internal float LegError(BodyRead b)=>Math.Max(Deg(Left,b.Left),Deg(Right,b.Right));
}

internal sealed partial class LocalAnimation
{
    internal readonly record struct Checkpoint(BodyRead Src,BodyRead Write,BodyRead Next,
        int Passes,int Changed,float Spin,float Phase,float Grip,int Weight);
}

// One local test per file. Single producer on the framework thread.
// UTF-8 chunks go to a bounded background queue. No game object leaves this thread.
internal sealed class MotionTrace
{
    private const string Fields="frame ms dt gait phase group node cause serial age clip clock weight legs speed axis relativeYaw travelDelta rigDelta heading prediction spin turnMode bend depth slope stretch shiftCM viewOK viewDeg ground groundTime realCM curveCM priorCM peakCM askMM nativeMM grantMM loadClip loadTime loadWeight jumpCue jumpSeconds sideTarget sideMix sideLead sideSplit sideFollow sideSplice callbackN commit bones posePhase callbackSpin grip rawY writeY nextY rawHead writeHead nextHead footL footR nextL nextR appliedDeg nextDeg legWriteDeg legNextDeg worldHips nextHips nextHeadYaw";
    private readonly string dir;
    private readonly StringBuilder batch=new(32768);
    private string? pending;
    private string file="";
    private Task writer=Task.CompletedTask;
    private long start;
    private float initial;
    private int batches;
    private volatile bool failed;
    internal int Frames {get; private set;}
    internal bool On {get;private set;}
    internal bool Armed {get;private set;}
    internal string Status=>failed?"写入失败":Armed?"等待疾跑急停或折返":On?$"记录中  {Frames} 帧":$"记录已停  {Frames} 帧";
    internal MotionTrace(string parent)
    {
        dir=Path.Combine(parent,"MotionTrace");
        if(!LocalPath.Safe(dir)){failed=true;return;}
        // An explicit local one-shot request can start a comparison on
        // hot reload. Normal sessions stay off unless armed from the panel.
        try
        {
            var request=Path.Combine(dir,"arm-once.txt");
            if(!LocalPath.Safe(request) || !File.Exists(request))return;
            var version=typeof(MotionTrace).Assembly.GetName().Version?.ToString();
            var tag=File.ReadAllText(request).Trim();
            if(tag==version)Start();
            if(tag=="pivot="+version){file=NextPath();Armed=true;}
        }
        catch {failed=true;On=false;}
    }
    private string NextPath()=>Enumerable.Range(0,4).Select(i=>Path.Combine(dir,$"graph-{i}.tsv"))
        .Where(LocalPath.Safe).OrderBy(File.GetLastWriteTimeUtc).First();
    internal void Start()
    {
        if(On || !writer.IsCompleted || (!Armed && !LocalPath.Safe(dir)))return;
        try
        {
            if(!Armed)file=NextPath();
            Armed=false;
            string path=file;
            start=Stopwatch.GetTimestamp();Frames=0;initial=0;pending=null;failed=false;On=true;
            // No synchronous disk I/O on the first reversal. Flush chains
            // off this same task, so a header always precedes its frames.
            writer=Task.Run(()=>
            {
                try
                {
                    if(!LocalPath.Safe(dir))throw new IOException("Trace folder");
                    Directory.CreateDirectory(dir);
                    if(!LocalPath.Safe(path))throw new IOException("Trace target");
                    File.WriteAllText(path,Fields.Replace(' ','\t')+"\n");
                    string request=Path.Combine(dir,"arm-once.txt");
                    if(!LocalPath.Safe(request) || !File.Exists(request))return;
                    var version=typeof(MotionTrace).Assembly.GetName().Version?.ToString();
                    string tag=File.ReadAllText(request).Trim();
                    if(tag==version || tag=="pivot="+version)File.WriteAllText(request,"done");
                }
                catch {failed=true;}
            });
        }
        catch {failed=true;On=false;}
    }
    internal void Flush()
    {
        if(batch.Length==0)return;
        if(Volatile.Read(ref batches)>4){On=false;failed=true;batch.Clear();return;}
        string path=file,part=batch.ToString();batch.Clear();
        Interlocked.Increment(ref batches);
        writer=writer.ContinueWith(_=>{
            try {if(!LocalPath.Safe(path))throw new IOException("Trace target");File.AppendAllText(path,part);}
            catch {failed=true;}
            finally {Interlocked.Decrement(ref batches);}
        },TaskScheduler.Default);
    }
    internal void Stop()
    {
        if(Armed)
        {
            Armed=false;
            try
            {
                var request=Path.Combine(dir,"arm-once.txt");
                if(LocalPath.Safe(request) && File.Exists(request) && File.ReadAllText(request).Trim()=="pivot="+typeof(MotionTrace).Assembly.GetName().Version?.ToString())
                    File.WriteAllText(request,"done");
            }catch {failed=true;}
        }
        if(!On)return;
        Finish(default);On=false;Flush();
    }
    internal void Close(){if(On)Stop();try{writer.Wait(350);}catch{}}
    private static string Format(FormattableString s)=>s.ToString(CultureInfo.InvariantCulture).Replace(' ','\t');
    internal void Finish(LocalAnimation.Checkpoint b)
    {
        if(pending==null)return;
        var a=b.Src;var w=b.Write;var n=b.Next;
        float Local(BodyRead sample,float v)=>sample.Valid && float.IsFinite(v)?MotionMath.Wrap(v-initial)*MotionMath.Deg:0;
        batch.Append(pending).Append('\t').Append(Format($"{b.Passes} {b.Weight} {b.Changed} {b.Phase:F4} {b.Spin:F2} {b.Grip:F3} {a.Height:F4} {w.Height:F4} {n.Height:F4} {a.Head:F4} {w.Head:F4} {n.Head:F4} {w.FootL:F4} {w.FootR:F4} {n.FootL:F4} {n.FootR:F4} {BodyRead.Deg(a.Waist,w.Waist):F2} {BodyRead.Deg(w.Waist,n.Waist):F2} {a.LegError(w):F2} {w.LegError(n):F2} {Local(w,w.HipsYaw):F2} {Local(n,n.HipsYaw):F2} {Local(n,n.HeadYaw):F2}")).Append('\n');
        pending=null;
        if(Frames%48==0)Flush();
    }
    internal void Capture(in AnimationFrame a)
    {
        if(!On)return;
        double ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if(failed || ms>240000 || Frames>=25000){Stop();return;}
        var f=a.Input;var g=f.Travel;var m=a.Motion;var k=a.State;var t=a.Tree;var w=a.Warp;
        if(Frames==0)initial=f.Facing;
        float Deg(float x)=>MotionMath.Wrap(x)*MotionMath.Deg;
        pending=Format($"{++Frames} {ms:F2} {f.Dt:F5} {f.Binding.Gait} {f.Binding.Phase:F5} {k.Group} {k.Node} {a.Cause} {k.Serial} {a.Age:F5} {t.Action.Clip?.Name??t.Basis.Low.Clip!.Name} {(t.Action.Clip==null?t.Basis.Low.Seconds:t.Action.Seconds):F5} {t.Mask.Core:F4} {t.Mask.Legs:F4} {m.Speed:F3} {f.Input} {Deg(f.Facing-initial):F2} {Deg(m.Heading-f.Facing):F2} {Deg(f.RigYaw-f.Facing):F2} {Deg(w.Heading-initial):F2} {Deg(m.Forecast-initial):F2} {w.Authority:F3} {k.Mode} {Deg(a.Bend):F2} {a.Depth:F4} {m.Slope:F4} {w.Stride:F4} {w.WeightShift.Length()*100:F3} {(float.IsFinite(f.View)?1:0)} {(float.IsFinite(f.View)?Deg(f.View-initial):0):F2} {g.Mode} {g.Elapsed:F5} {100*g.Metres:F3} {100*g.Scheduled:F3} {100*g.Prior:F3} {100*g.Peak:F3} {1000*g.Asked:F3} {1000*g.Native:F3} {1000*g.Granted:F3} {t.BrakeLead.Clip?.Name??"-"} {t.BrakeLead.Seconds:F5} {t.BrakeWeight:F4} {f.Jump.Cue} {f.Jump.Seconds:F5} {f.Binding.Strafe:F4} {t.Sources.Lateral:F4} {t.Sources.Entry.Lead:F4} {t.Sources.Entry.Split:F4} {t.Sources.Entry.Follow:F4} {(t.Sources.Entry.Splice?1:0)}");
    }
}
