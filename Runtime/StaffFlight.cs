using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using static Kinesis.MotionMath;

namespace Kinesis;

// The prop and both wrist references are in the evaluated pelvis frame.
// No game attachment, item, status or mount is involved.
internal readonly record struct StaffKey(Vector3 Offset, Quaternion Rotation, Vector3 Left, Vector3 Right, float Grip)
{
    internal bool Valid=>Offset.LengthSquared()<2 && Rotation.LengthSquared() is >.999f and <1.001f &&
        Left.LengthSquared()<4 && Right.LengthSquared()<4 && Grip is >=0 and <=1;
    internal static StaffKey Mix(in StaffKey a,in StaffKey b,float w)=>new(
        Vector3.Lerp(a.Offset,b.Offset,w),Quaternion.Slerp(a.Rotation,b.Rotation,w),
        Vector3.Lerp(a.Left,b.Left,w),Vector3.Lerp(a.Right,b.Right,w),float.Lerp(a.Grip,b.Grip,w));
}

internal sealed record StaffTrack(Clip Body, StaffKey[] Keys)
{
    internal StaffKey At(in Sample s)=>StaffKey.Mix(Keys[s.A],Keys[s.B],s.Weight);
}

internal sealed class StaffLibrary
{
    private readonly StaffTrack[] tracks=new StaffTrack[2];
    internal StaffTrack this[Side side]=>tracks[(int)side];

    internal StaffLibrary(MotionKit kit,int stride)
    {
        using var raw=kit.Open("Glide.gz");
        using var input=new GZipStream(raw,CompressionMode.Decompress);
        using var reader=new BinaryReader(input);
        if(!reader.ReadBytes(4).AsSpan().SequenceEqual("GF01"u8))throw new InvalidDataException("Glide header");
        foreach(var side in Enum.GetValues<Side>())
        {
            var clip=new Clip(reader,stride,ride:true);
            if(clip.Name!=(side==Side.Left?"glide_l":"glide_r") || clip.Frames!=226 ||
                clip.From!=Gait.Sprint || clip.To!=Gait.Sprint)throw new InvalidDataException("Glide body");
            var keys=new StaffKey[clip.Frames];
            input.ReadExactly(MemoryMarshal.AsBytes(keys.AsSpan()));
            if(keys.Any(k=>!k.Valid) || keys[32]!=keys[136] || clip.Waist[32]!=clip.Waist[136])
                throw new InvalidDataException("Glide attachment");
            var a=clip.At(32/60f,Foot.Peet);var b=clip.At(136/60f,Foot.Peet);
            for(int j=0;j<stride;j++)
                if(Math.Abs(Quaternion.Dot(a.Rotation(j),b.Rotation(j)))<.99999f)
                    throw new InvalidDataException("Glide seam");
            tracks[(int)side]=new(clip,keys);
        }
        if(input.ReadByte()!=-1)throw new InvalidDataException("Glide trailer");
    }

    // Fit the two Gilberta takes once, before either the live graph or GPose
    // samples them. The original deep chest lean puts the neck nearly horizontal.
    // Work in the unbanked clip frame so turns and photo orientation stay intact.
    internal void FitRider(Joint[] joints)
    {
        string[] chain=["n_hara","j_sebo_a","j_sebo_b","j_sebo_c","j_kubi","j_kao"];
        var ids=Array.ConvertAll(chain,name=>Array.FindIndex(joints,j=>j.Name==name));
        for(int k=0;k<ids.Length;k++)
            if(ids[k]<0 || k>0 && joints[ids[k]].Parent!=chain[k-1])
                throw new InvalidDataException("Rider spine "+chain[k]);

        // The FF clip's reference neck-to-head lever points 27.51 degrees
        // forward of vertical. The authored lever was vertical. Correct this
        // in neck space before sharing the head turn across the two joints.
        var referenceRay=Vector3.Transform(Vector3.UnitX,
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ,-27.51f*Rad));
        var neckBind=Quaternion.CreateFromAxisAngle(Vector3.UnitZ,25.012f*Rad);
        var headBind=Quaternion.CreateFromAxisAngle(Vector3.UnitZ,62.488f*Rad);
        foreach(var track in tracks)
        {
            var clip=track.Body;
            var keys=clip.Rotations[0];
            for(int f=0;f<clip.Frames;f++)
            {
                // The returning run already has a natural head carriage. Fade
                // out as the rider straightens, before the landing at key 186.
                float amount=Ease((178-f)/16f);
                if(amount==0)break;
                int at=f*clip.Stride;
                Quaternion chest=Quaternion.Identity;
                for(int k=0;k<4;k++)chest*=keys[at+ids[k]];
                chest=Quaternion.Normalize(chest);
                ref var neck=ref keys[at+ids[4]];
                ref var head=ref keys[at+ids[5]];
                var gaze=Quaternion.Normalize(neck*head);

                // +X points along the neck bone. In head space -Y is up and
                // +X is forward. Keep the recorded sway and lightly support
                // the longer lever with rider up and the direction of gaze.
                var up=Vector3.Transform(Vector3.UnitY,Quaternion.Conjugate(chest));
                var axis=.65f*Vector3.Transform(referenceRay,neck)+.17f*up
                    +Vector3.Transform(new Vector3(.06f,-.12f,0),gaze);
                // Share the side glance between joints before solving the swing.
                // The inverse adjustment preserves the full authored gaze.
                var twist=Quaternion.Slerp(neckBind,gaze*Quaternion.Conjugate(headBind),.30f);
                var fitted=LegIk.FromTo(Vector3.Transform(Vector3.UnitX,twist),axis)*twist;
                neck=Quaternion.Normalize(Quaternion.Slerp(neck,fitted,amount));
                head=Quaternion.Normalize(Quaternion.Conjugate(neck)*gaze);
            }
        }
    }
}

internal readonly record struct AerialFrame(int Serial,Side Side,float Age,float Release,
    Sample Ride,Sample Leave,float Join,float Weight,float Opacity,float Heading,float Bank,StaffKey Prop,ThunderMode Thunder=ThunderMode.None,
    float EarlyReturn=float.PositiveInfinity)
{
    internal bool Active=>Ride.Clip!=null;
    internal bool Exiting=>Active && Release>=0;
    internal bool IsThunder=>Thunder!=ThunderMode.None;
    internal float Volume=>IsThunder?1:Exiting?1-Ease((Release*60-12)/9):1;
    // The sole clears the ground two frames into takeoff. It lands 49 frames
    // into the dismount, well after the prop fades at frame 24.
    internal bool Airborne=>Active && (IsThunder? (Exiting? Release*60<ThunderClock.Contact : Age>=ThunderClock.Vanish) : Age*60>=2 && (!Exiting || Release*60<49));
    internal Quaternion Rotation(int j)=>Join<=0?Ride.Rotation(j):
        Join>=1?Leave.Rotation(j):Quaternion.Slerp(Ride.Rotation(j),Leave.Rotation(j),Join);
    internal Vector3 Offset=>Vector3.Lerp(Ride.Local(1),Leave.Local(1),Join);
}

// This clock owns only a visual layer. The underlying graph keeps following
// real movement, so a stop lands on the ground branch and a lost sprint on a
// live run. It never extends an input, moves the actor, or changes game speed.
internal sealed class StaffClock(StaffLibrary tracks)
{
    internal const double Threshold=3;
    internal const int ExitFrames=68;
    private const int LoopStart=32,LoopEnd=136,ExitStart=137;
    private double qualifying,gap,age,release;
    private bool on;
    private int serial;
    private Side side;
    private float yaw,roll,missing,returnArc;
    private bool returning;
    internal void Clear()
    {
        qualifying=gap=age=0;release=-1;
        on=returning=false;yaw=roll=missing=returnArc=0;
    }
    internal AerialFrame Advance(in AnimationFrame frame)
    {
        var f=frame.Input;var motion=frame.Motion;float dt=f.Dt;
        float ground=Wrap(f.RigYaw+Wrap(frame.Warp.Heading-f.RigYaw)*frame.Warp.Authority);
        bool directed=f.AutoRun || f.Input.Direction() || f.Input.Chord() || f.Input==StrideKey.Lateral;
        bool sprint=f.Binding.Gait==Gait.Sprint && !f.Binding.Paw && !f.Travel.Stop;
        bool driving=sprint && motion.Moving;
        bool reversing=directed && !f.Travel.Stop && frame.State.Gait==Gait.Sprint &&
            (sprint || !motion.Moving && f.Binding.Gait==Gait.Idle) &&
            (frame.State.Node==Node.Pivot || f.Travel.Pivot);
        // A new held sprint can begin before the previous landing ends.
        // Charge it from the first actual stride, never from a buff at rest.
        if(!on || release>=0)
        {
            // High-rate samples can arrive as zero followed by two strides.
            // Credit that short gap only when movement actually resumes.
            if(driving){qualifying+=dt+gap;gap=0;}
            else if(reversing)gap=0;
            else if(sprint && directed && qualifying>0 && gap+dt<=.065)gap+=dt;
            else qualifying=gap=0;
        }
        if(!on)
        {
            if(!driving || qualifying+1e-6<Threshold)return default;
            side=frame.Tree.Basis.Phase<.5f?Side.Right:Side.Left;
            yaw=ground;age=Math.Max(0,qualifying-Threshold);
            qualifying=0;release=-1;on=true;
            serial=serial==int.MaxValue?1:serial+1;
        }
        else
        {
            age+=dt;
            if(release>=0)release+=dt;
            else
            {
                // A pivot can briefly take all velocity out of the body. Do
                // not dismount for the plant or one stationary sample at high FPS.
                missing=driving?0:missing+dt;
                if(!driving && ((!reversing && (!sprint || !directed || missing>=.065f)) || missing>.60f))
                    release=0;
            }
        }
        float exit=(float)(release*60);
        if(exit>=ExitFrames)
        {
            double next=qualifying,pending=gap;
            Clear();qualifying=next;gap=pending;
            return default;
        }
        float elapsed=(float)age;
        float enter=Ease(elapsed/.202f);
        // The moving ground graph may be rotating through a different arc
        // than the staff. Transfer the heading while the prop disappears,
        // before the full-body landing mix. Choose a single signed residual
        // once so that crossing +/-pi cannot switch sides halfway through.
        float desired=motion.Moving?motion.Heading:yaw;
        float turn=Wrap(desired-yaw);
        if(Math.Abs(turn)>3.06f)turn=MathF.CopySign(Math.Abs(turn),side==Side.Left?1:-1);
        if(exit<18)
            yaw=Wrap(yaw+Math.Clamp(turn*Damp(dt,.078f)*enter,-10.8f*dt,10.8f*dt));
        else
        {
            if(!returning){returning=true;returnArc=Wrap(yaw-ground);}
            yaw=Wrap(ground+returnArc*(1-Ease((exit-18)/28)));
        }
        roll+=Damp(dt,.1f)*(Math.Clamp(-turn*.27f,-.225f,.225f)-roll);
        return Sample(tracks,serial,side,age,release,yaw,roll);
    }

    // Shared by the live state machine and the in-place GPose clock. Only
    // Advance may decide whether a moving player gets on or off the staff.
    internal static AerialFrame Sample(StaffLibrary library,int serial,Side side,double seconds,double release,float yaw,float roll)
    {
        double path=seconds*60;
        float elapsed=(float)seconds,exit=(float)(release*60);
        float cursor=path<LoopEnd?(float)path:LoopStart+(float)((path-LoopStart)%(LoopEnd-LoopStart));
        var take=library[side];
        var a=take.Body.At(cursor/60,Foot.Peet);
        var b=take.Body.At((ExitStart+Math.Max(0,exit))/60,Foot.Peet);
        float join=Ease(exit/16f);
        float enter=Ease(elapsed/.202f);
        // Retain contact at exit +49 (source 169, packed 186). Finish the
        // hand-back before the two original running steps if the actor stopped.
        float settle=Ease((exit-46)/22);
        float opacity=Ease((elapsed-.032f)/.106f)*(1-Ease((exit-20)/4));
        var prop=StaffKey.Mix(take.At(a),take.At(b),join);
        return new(serial,side,elapsed,(float)release,a,b,join,enter*(1-settle),opacity,
            yaw,roll*(1-Ease((exit-8)/30)),prop);
    }
}

internal sealed class AerialLayer(MotionBank bank)
{
    // Keep solver history and the contact search on the unmodified ground graph.
    private readonly BonePose[] ground=new BonePose[bank.Joints.Length];
    private bool saved;
    internal bool Visible=>saved;
    internal void Reset()=>saved=false;
    internal void Restore(BonePose[] pose)
    {
        if(saved)ground.CopyTo(pose,0);
        saved=false;
    }
    internal void Apply(in AerialFrame frame,BonePose[] pose,bool[] owned,Quaternion parent,Quaternion visual,ContactFit fit)
    {
        if(!frame.Active)return;
        pose.CopyTo(ground,0);
        saved=true;
        Quaternion orientation=Quaternion.Normalize(Quaternion.Conjugate(parent)*Yaw(frame.Heading)*
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ,frame.Bank));
        for(int j=0;j<pose.Length;j++)
        {
            if(!owned[j] || bank.Joints[j].NativePhysics || bank.Joints[j].Part==Part.Ears)continue;
            ref var output=ref pose[j];
            Quaternion q=frame.Rotation(j);
            if(j==0)
            {
                // Mix the two local tilts in the same heading frame. A raw
                // slerp between opposed world headings can flip its short arc.
                var redirect=Quaternion.Normalize(Quaternion.Conjugate(parent)*Yaw(frame.Heading)*
                    Quaternion.Conjugate(visual)*parent);
                output.Rotation=redirect*output.Rotation;
                q=orientation*q;
                output.Offset=Vector3.Lerp(Vector3.Transform(output.Offset,redirect),
                    Vector3.Transform(frame.Offset,orientation),frame.Weight);
            }
            output.Rotation=Quaternion.Normalize(Quaternion.Slerp(output.Rotation,q,frame.Weight));
        }
        // Two individually valid landings can extend a bent leg below the
        // plane after local rotations are blended. Recheck the actual sole.
        // This correction is visual only and is not fed to the next step.
        if(frame.Weight>0)
        {
            float clearance=fit.Support(pose,Foot.Peet).Height;
            pose[0].Offset.Y+=Math.Max(0,.0007f-clearance);
        }
    }
}
