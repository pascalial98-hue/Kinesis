using System.Numerics;
using static Kinesis.MotionMath;
namespace Kinesis;

internal sealed partial class ContactFit
{
    // A lateral stride can end in flight, in double support or in a
    // crossover. Keep the two solved feet, not the last raw game clip.
    // Everything here is relative to the skeleton. No travel is requested.
    private readonly record struct Landing(LegDescriptor Start,LegDescriptor End,
        int Loaded,float Span,float Across,float Load,float Cross);
    private Landing landing;

    internal void Handoff(in AnimationFrame frame,PlantHint last,BonePose[] target)
    {
        landing=default;
        if(frame.Cause!=Change.LateralStop || frame.Tree.Sources.Stock || !last.Pose.Usable)return;
        var p=last.Pose;
        var next=Features(target);
        float across=MathF.Sin(frame.Motion.Heading-frame.Input.RigYaw);
        // Prefer an actual support. In flight prefer a descending pad
        // over a still-rising one at roughly the same height.
        float Cost(float h,float v,float x)=>h+Math.Clamp(v*.029f,-.065f,.065f)-.035f*x*across;
        int load=last.Usable?last.Side:
            Cost(p.LeftHeight,last.VelocityL.Y,p.Left.X)<=Cost(p.RightHeight,last.VelocityR.Y,p.Right.X)?0:1;
        float power=Ease(frame.Motion.Smoothed/5f);
        float cross=Ease((.12f-(p.Left.X-p.Right.X))/.35f);
        landing=new(p,next,load,frame.Tree.JoinSeconds,across,power,cross);
    }

    private void Absorb(BonePose[] pose,float u)
    {
        var l=landing;
        float x=l.Loaded==0?l.Start.Left.X:l.Start.Right.X;
        float side=Math.Clamp((x-l.Start.Pelvis.X)*.19f,-.045f,.045f);
        float load=Ease(u/.31f)*(1-Ease((u-.31f)/.60f));
        float carry=Ease(u/.24f)*(1-Ease((u-.24f)/.64f));
        ref var centre=ref pose[waist].Offset;
        centre.X+=side*load+l.Across*(.012f+.026f*l.Load)*carry;
        centre.Y-=(.018f+.031f*l.Load)*load;
    }

    private void RecoverLeg(BonePose[] pose,int side,Quaternion parent,Surface current,float floor,float u)
    {
        var l=landing;
        var leg=legs[side];
        var from=side==0?l.Start.Left:l.Start.Right;
        var to=side==0?l.End.Left:l.End.Right;
        var h0=side==0?l.Start.LeftHeight:l.Start.RightHeight;
        var h1=side==0?l.End.LeftHeight:l.End.RightHeight;
        bool loaded=side==l.Loaded;
        float reach=Vector2.Distance(Horizontal(from),Horizontal(to));
        float far=Ease((reach-.09f)/.41f);
        float air=Ease((h0-.018f)/.16f);
        // Catch a descending step, let the free leg pass, then unroll
        // the loaded foot for the final small stance adjustment.
        float liftOff=loaded?.40f-.25f*far:.012f;
        float plant=loaded?.94f:.80f;
        float phase=Unit((u-liftOff)/(plant-liftOff));
        float recovery=Ease(phase);
        float time=loaded?.29f+.05f*air:.78f;
        float height=h0*(1-Ease(u/time))+Math.Max(.0015f,h1)*Ease(u/time);
        float arc=MathF.Sin(phase*MathF.PI);
        // The loaded pad rolls on the ground until the free pad lands.
        float toeRoll=Ease((u-.755f)/.105f)*(1-Ease((u-.86f)/.10f));
        height+=(loaded?.010f*toeRoll:.046f*arc*arc*(1-.70f*air))*Ease(reach/.16f);
        // Leave space for the other pad when unwinding a crossover.
        var goal=Vector2.Lerp(Horizontal(from),Horizontal(to),recovery);
        goal.Y+=(side==0?-1:1)*.118f*l.Across*l.Cross*arc*arc;
        var flat=goal-Horizontal(current.Sole);
        float weight=1-Ease((u-.87f)/.13f);
        float dy=Math.Max(.00125f-floor,(height-floor)*weight);
        Solve(pose,leg,parent,flat*weight,dy);
        if(u<.135f)leg.Entry.EaseTo(pose,leg,Links.Read(pose,leg),Ease(u/.135f));
    }
}
