using System.IO.Compression;
using static Kinesis.MotionMath;

namespace Kinesis;

internal enum ThunderMode : byte { None, Surge, Stand, Jog, Sprint }

// The original clip has a teleport inside its invisible window. Pack only
// visible samples, with a common 26-frame landing prefix for each side.
internal sealed class ThunderLibrary
{
    private readonly Clip[,] parts=new Clip[2,4];
    internal Clip this[Side side,ThunderMode mode]=>parts[(int)side,(int)mode-1];
    internal ThunderLibrary(MotionKit kit,int stride)
    {
        using var raw=kit.Open("Thunder.gz");
        using var gz=new GZipStream(raw,CompressionMode.Decompress);
        using var reader=new BinaryReader(gz);
        if(!reader.ReadBytes(4).AsSpan().SequenceEqual("ZT01"u8))throw new InvalidDataException("Thunder header");
        foreach(var side in Enum.GetValues<Side>())
        {
            string id=side==Side.Left?"l":"r";
            void Read(ThunderMode mode,string name,int frames,Gait to)
            {
                var c=new Clip(reader,stride,ride:true);
                if(c.Name!=name || c.Frames!=frames || c.From!=Gait.Sprint || c.To!=to)
                    throw new InvalidDataException("Thunder clip "+name);
                parts[(int)side,(int)mode-1]=c;
            }
            Read(ThunderMode.Surge,"vanish_"+id,7,Gait.Sprint);
            Read(ThunderMode.Stand,"return_"+id+"_stop",128,Gait.Idle);
            Read(ThunderMode.Jog,"return_"+id+"_jog",64,Gait.Run);
            Read(ThunderMode.Sprint,"return_"+id+"_sprint",64,Gait.Sprint);
            var stop=this[side,ThunderMode.Stand];
            foreach(var mode in new[]{ThunderMode.Jog,ThunderMode.Sprint})
            {
                var next=this[side,mode];
                if(!stop.Waist.AsSpan(0,26).SequenceEqual(next.Waist.AsSpan(0,26)) ||
                   !stop.Rotations[0].AsSpan(0,26*stride).SequenceEqual(next.Rotations[0].AsSpan(0,26*stride)))
                    throw new InvalidDataException("Thunder contact mismatch");
            }
        }
        if(gz.ReadByte()!=-1)throw new InvalidDataException("Thunder trailer");
    }
}

// Measured movement runs the clock. A hidden interval can last any number
// of seconds. No position, rotation, action, character state or input writes.
internal sealed class ThunderClock(ThunderLibrary tracks)
{
    internal const float Vanish=.1145f;
    internal const int Contact=24;
    internal const int LoopFrames=576;
    private double charge,gap,age,exit=-1;
    private float yaw,stalled,slowTime,neutralTime;
    // A key swap can present a few neutral frames before the ground graph
    // sees the opposite direction. Keep the same visual and audio session
    // while classifying that gap. This never feeds the movement controller.
    internal const float NeutralGrace=.125f,SteeringGrace=.22f,PivotGrace=.56f;
    private bool redirected;
    internal float PendingSeconds=>mode==ThunderMode.Surge?stalled:0;
    private int serial;
    private Side side;
    private ThunderMode mode;
    private bool returnRequested;
    private const float Commit=.018f,Ready=Vanish+.115f;
    internal bool Active=>mode!=ThunderMode.None;
    // The landing clips supply the entire braking step from the first flash on.
    internal bool OwnsBrake=>Active && (mode!=ThunderMode.Surge || age>=Commit);
    internal static int End(ThunderMode mode)=>mode==ThunderMode.Stand?127:63;
    internal static double Duration(ThunderMode mode,float early)=>Math.Min(End(mode)/60d,early+.19);
    internal void Clear()
    {
        redirected=returnRequested=false;
        charge=gap=age=stalled=slowTime=neutralTime=yaw=0;exit=-1;mode=ThunderMode.None;late=float.PositiveInfinity;
    }
    private bool ConfirmStop(in AnimationFrame frame,bool directed,bool moving)
    {
        if(moving)
        {
            stalled=slowTime=neutralTime=0;redirected=false;
            return false;
        }
        var f=frame.Input;
        stalled+=f.Dt;
        // Idle can arrive *before* Pivot. During a confirmed pivot the
        // binding can also pass through a slow ground gait at the apex.
        redirected|=frame.Motion.Reverse || frame.Motion.Cross || f.Input.Chord() ||
            f.Travel.Pivot || frame.State is { Node:Node.Pivot,Gait:Gait.Sprint };
        bool slower=f.Binding.Gait is Gait.Run or Gait.Walk && frame.Motion.Moving;
        neutralTime=directed?0:neutralTime+f.Dt;
        // A single jog sample at the end of a neutral gap is ambiguous.
        // Count it from the first actual slower stride, not from key-up.
        slowTime=slower?slowTime+f.Dt:0;
        return neutralTime>=NeutralGrace || slowTime>=(redirected?NeutralGrace:.055f) ||
               stalled>=(redirected?PivotGrace:SteeringGrace);
    }

    internal AerialFrame Advance(in AnimationFrame frame,bool enabled)
    {
        var f=frame.Input;
        float dt=f.Dt;
        bool directed=f.AutoRun || f.Input.Direction() || f.Input.Chord() || f.Input==StrideKey.Lateral;
        bool sprint=f.Binding.Gait==Gait.Sprint && !f.Binding.Paw && !f.Travel.Stop;
        bool moving=sprint && frame.Motion.Moving;
        bool turning=directed && !f.Travel.Stop && frame.State.Gait==Gait.Sprint &&
            (sprint || !frame.Motion.Moving && f.Binding.Gait==Gait.Idle) &&
            (frame.State.Node==Node.Pivot || f.Travel.Pivot);
        float baseYaw=Wrap(f.RigYaw+Wrap(frame.Warp.Heading-f.RigYaw)*frame.Warp.Authority);
        if(mode!=ThunderMode.Surge)
        {
            if(!enabled)charge=gap=0;
            else if(moving){charge+=dt+gap;gap=0;}
            else if(turning)gap=0;
            else if(sprint && directed && charge>0 && gap+dt<=.065)gap+=dt;
            else charge=gap=0;
        }
        if(mode==ThunderMode.None)
        {
            if(!enabled || !moving || charge+1e-6<StaffClock.Threshold)return default;
            serial=serial==int.MaxValue?1:serial+1;
            mode=ThunderMode.Surge;side=frame.Tree.Basis.Phase<.5f?Side.Right:Side.Left;
            age=Math.Max(0,charge-StaffClock.Threshold);
            charge=gap=stalled=slowTime=neutralTime=0;exit=-1;yaw=baseYaw;redirected=returnRequested=false;
        }
        else
        {
            age+=dt;
            if(mode==ThunderMode.Surge)
            {
                if(!enabled)returnRequested=true;
                bool stopping=ConfirmStop(frame,directed,moving);
                // Turning during the short launch must not latch a landing.
                // An explicit switch-off, unlike a neutral frame, is final.
                if(returnRequested && age-dt<Commit){Clear();return default;}
                if((returnRequested || stopping) && age>=Ready)exit=0;
            }
            else exit+=dt;
            if(exit>=0)
            {
                // A cancelled sprint can report one stale sprint sample.
                // Decide the destination at contact, while all three tracks agree.
                bool stop=f.Travel.Stop || !directed && !frame.Motion.Moving || f.Binding.Gait==Gait.Idle;
                ThunderMode target=stop?ThunderMode.Stand:sprint?ThunderMode.Sprint:ThunderMode.Jog;
                if(exit*60<=Contact+1 || mode==ThunderMode.Surge)mode=target;
                // Release the pose early if the player moves again during the
                // standing recovery. The low point of the landing still plays.
                if(exit*60>Contact+1 && (mode==ThunderMode.Stand
                    ?directed && frame.Motion.Moving && !stop:stop))
                    late=Math.Min(late,(float)exit);
            }
            float desired=frame.Motion.Moving?frame.Motion.Heading:yaw;
            float back=Ease(((float)exit*60-12)/31);
            desired=Wrap(desired+Wrap(baseYaw-desired)*back);
            // A fresh reverse input often arrives after the landing contact.
            // Keep the angular cap until the underlying heading has caught up,
            // even when the last pose sample is already fully blended out.
            yaw=Wrap(yaw+Math.Clamp(Wrap(desired-yaw)*(back>=1?1:Damp(dt,.047f)),-17*dt,17*dt));
            if(exit>=0)
            {
                double end=Duration(mode,late);
                if(exit>=end && (Math.Abs(Wrap(yaw-baseYaw))<.01f || exit>=end+.24))
                {
                    mode=ThunderMode.None;late=float.PositiveInfinity;exit=-1;return default;
                }
            }
        }
        return Sample(tracks,serial,side,age,exit,yaw,mode,late);
    }
    private float late=float.PositiveInfinity;

    internal static AerialFrame Sample(ThunderLibrary bank,int serial,Side side,double age,double exit,
        float yaw,ThunderMode mode,float late=float.PositiveInfinity)
    {
        float elapsed=(float)age,f=(float)exit*60;
        bool leaving=exit>=0;
        var clip=bank[side,mode];
        var s=clip.At(leaving?(float)exit:MathF.Min(.1f,elapsed),Foot.Peet);
        float fade=mode==ThunderMode.Stand?Ease((f-92)/35):Ease((f-35)/28);
        if(float.IsFinite(late))fade=Math.Max(fade,Ease(((float)exit-late)/.19f));
        // Keep the hidden pose continuous with the first visible return.
        // Hold the destination sample under the light, never source frames 7–14.
        // The authored takeoff starts in a deep crouch. Finish the blend
        // under the flash so even a release on frame two keeps a soft knee.
        float mix=leaving?1-fade:Ease(elapsed/.16f);
        float light=leaving?1-Ease((f-13)/33):Ease(elapsed/.065f);
        if(!leaving && elapsed>Vanish)
        {
            var landing=bank[side,ThunderMode.Stand].At(0,Foot.Peet);
            return new(serial,side,elapsed,-1,s,landing,Ease((elapsed-Vanish)/(Ready-Vanish)),mix,light,yaw,0,default,mode);
        }
        return new(serial,side,elapsed,(float)exit,s,s,0,mix,light,yaw,0,default,mode,late);
    }
}
