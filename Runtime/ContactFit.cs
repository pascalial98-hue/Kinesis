using System.Numerics;
using static Kinesis.MotionMath;
using System.Reflection;

namespace Kinesis;

// Contact projection for every locomotion node. Neither actor coordinates
// nor static height are changed. Measurements in the authored skeleton's
// local space keep the existing height plugin and the user's C+ scale intact.
internal sealed partial class ContactFit
{
    private readonly record struct Contact(Vector4 Shin, Vector4 Ankle, Vector4 Toe);
    private sealed class Leg(int hip, int mid, int shin, int ankle, int toe)
    {
        internal readonly int Hip=hip, Mid=mid, Shin=shin, Ankle=ankle, Toe=toe;
        internal Links Entry;
        internal readonly Vector3[] Offsets = new Vector3[5];
        internal readonly Contact[][] Sole = new Contact[1][];
    }
    private readonly Leg[] legs = new Leg[2];
    private readonly int waist, pelvis;
    private readonly bool rossi;

    internal ContactFit(MotionBank bank)
    {
        rossi=bank.Kit.Rossi;
        int J(int n)
        {
            var i = Array.FindIndex(bank.Joints, x => x.Index == n);
            return i>=0 ? i : throw new InvalidDataException("Leg channel");
        }
        waist=J(1); pelvis=J(3);
        using var resource=bank.Kit.Open("Contact20.bin")
            ?? throw new InvalidDataException("Contact20");
        using var r = new BinaryReader(resource);
        if (!r.ReadBytes(4).AsSpan().SequenceEqual("P2FT"u8)) throw new InvalidDataException("P2FT");
        for (int i=0;i<2;i++)
        {
            var leg = legs[i] = new Leg(J(5+i),J(18+i),J(29+i),J(44+i),J(52+i));
            for(int j=0;j<5;j++)
            {
                var v=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
                if (!(v.Length() is > .03f and < .48f)) throw new InvalidDataException("Skeleton lengths");
                leg.Offsets[j]=v;
            }
        }
        Vector4 Vertex() => new(r.ReadSingle(),r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
        for(int v=0;v<1;v++)
        foreach (var leg in legs)
        {
            int n=r.ReadUInt16();
            if (n is < 3 or > 768) throw new InvalidDataException("Sole");
            var points=leg.Sole[v]=new Contact[n];
            for(int i=0;i<n;i++) points[i]=new(Vertex(),Vertex(),Vertex());
        }
    }
    private static Quaternion Swing(Vector3 a, Vector3 b)
    {
        float dot=Vector3.Dot(a,b);
        if(dot < -.999f) return Quaternion.Identity;
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(a,b),1+dot));
    }
    private static Vector4 Row(Vector3 pos, Quaternion q) =>
        new(Vector3.Transform(Vector3.UnitY,Quaternion.Conjugate(q)),pos.Y);

    private readonly record struct Surface(Vector3 Knee, Quaternion Shin, Vector3 Sole, Quaternion Ankle, Vector3 Tip, Quaternion Toe)
    {
        internal float Floor(Contact[] hull,Foot type)
        {
            var a=Row(Knee,Shin); var b=Row(Sole,Ankle); var c=Row(Tip,Toe);
            float y=float.MaxValue;
            foreach (var h in hull)
                y=Math.Min(y,Vector4.Dot(h.Shin,a)+Vector4.Dot(h.Ankle,b)+Vector4.Dot(h.Toe,c));
            return type==Foot.Peet ? y+.1113f : y;
        }
        private static Vector3 Point(Vector3 x,Quaternion q,Vector4 v)=>
            x*v.W+Vector3.Transform(new Vector3(v.X,v.Y,v.Z),q);
        internal Vector2 Horizontal(Contact h)
        {
            var x=Point(Knee,Shin,h.Shin)+Point(Sole,Ankle,h.Ankle)+Point(Tip,Toe,h.Toe);
            return new(x.X,x.Z);
        }
        internal Contact Patch(Contact[] hull,Foot type,float floor)
        {
            // Keep a material point on the actual equipped sole rather
            // than the ankle joint that rolls above it.
            var a=Row(Knee,Shin); var b=Row(Sole,Ankle); var c=Row(Tip,Toe);
            float total=0;
            Vector4 u=default,v=default,w=default;
            if(type==Foot.Peet) floor-=.1113f;
            foreach(var h in hull)
            {
                float gap=Vector4.Dot(h.Shin,a)+Vector4.Dot(h.Ankle,b)+Vector4.Dot(h.Toe,c)-floor;
                if(gap>.012f)continue;
                float alpha=MathF.Exp(-gap/.0025f);
                total+=alpha;u+=h.Shin*alpha;v+=h.Ankle*alpha;w+=h.Toe*alpha;
            }
            return total>.0001f?new(u/total,v/total,w/total):default;
        }
    }

    private Surface Shape(BonePose[] p,Leg l)
    {
        Quaternion parent=p[waist].Rotation*p[pelvis].Rotation;
        var d=l.Offsets;
        Quaternion a=parent*p[l.Hip].Rotation,b=a*p[l.Mid].Rotation,
            c=b*p[l.Shin].Rotation,e=c*p[l.Ankle].Rotation,f=e*p[l.Toe].Rotation;
        Vector3 hp=p[waist].Offset+Vector3.Transform(d[0],parent);
        var k=hp+Vector3.Transform(d[1],a)+Vector3.Transform(d[2],b);
        var s=k+Vector3.Transform(d[3],c);
        return new(k,c,s,e,s+Vector3.Transform(d[4],e),f);
    }
    internal PlantHint Support(BonePose[] p,Foot type)
    {
        var l=Shape(p,legs[0]);var r=Shape(p,legs[1]);
        var a=l.Floor(legs[0].Sole[(int)type],type);
        var b=r.Floor(legs[1].Sole[(int)type],type);
        // In flight the lower ankle can be the *trailing* leg. Pick
        // the foot reaching out to catch us, not the one leaving ground.
        int next=Math.Min(a,b)>.022f && Math.Abs(l.Sole.Z-r.Sole.Z)>.11f?
            (l.Sole.Z>r.Sole.Z?0:1):-1;
        return a<=b?new(0,a,l.Sole.Z,next):new(1,b,r.Sole.Z,next);
    }

    // A plant is a specific weighted patch on the equipped foot. Store
    // its offset relative to this actor, never an absolute game position.
    private sealed class Plant
    {
        internal Contact Patch;
        internal Vector2 Anchor,Correction;
        internal Links Previous,Start,Before;
        internal float AngularSpeed,Interval;
        internal float Age,Weight,Angle;
        internal bool Locked,Retired,Replanted;
        internal Surface Last;
        internal float LastFloor=1,Bridge;
        internal void Clear(){LastFloor=1;AngularSpeed=Interval=Bridge=Age=Weight=0;Anchor=Correction=default;Locked=Retired=Replanted=false;}
    }
    // A joint near full extension can be ill-conditioned with respect
    // to the ground constraint. Keep the previous *solved* chain rather
    // than just the last target. Limit isolated kicks during a handoff,
    // then project any remaining contact error back onto the sole.
    private readonly record struct Links(Quaternion Thigh,Quaternion Knee,Quaternion Shin,Quaternion Ankle)
    {
        internal static Links Read(BonePose[] p,Leg leg)=>new(p[leg.Hip].Rotation,p[leg.Mid].Rotation,p[leg.Shin].Rotation,p[leg.Ankle].Rotation);
        internal void Restore(BonePose[] p,Leg leg)
        {
            p[leg.Hip].Rotation=Thigh;p[leg.Mid].Rotation=Knee;
            p[leg.Shin].Rotation=Shin;p[leg.Ankle].Rotation=Ankle;
        }
        internal void EaseTo(BonePose[] p,Leg leg,in Links next,float u)
        {
            p[leg.Hip].Rotation=Quaternion.Normalize(Quaternion.Slerp(Thigh,next.Thigh,u));
            p[leg.Mid].Rotation=Quaternion.Normalize(Quaternion.Slerp(Knee,next.Knee,u));
            p[leg.Shin].Rotation=Quaternion.Normalize(Quaternion.Slerp(Shin,next.Shin,u));
            p[leg.Ankle].Rotation=Quaternion.Normalize(Quaternion.Slerp(Ankle,next.Ankle,u));
        }
        internal float Similarity(in Links a)=>
            Math.Min(Math.Min(Math.Abs(Quaternion.Dot(a.Thigh,Thigh)),Math.Abs(Quaternion.Dot(a.Knee,Knee))),
                     Math.Min(Math.Abs(Quaternion.Dot(a.Shin,Shin)),Math.Abs(Quaternion.Dot(a.Ankle,Ankle))));
    }
    private readonly Links[] chains=new Links[2];
    private bool solved;
    private readonly Plant[] pins=[new(),new()];
    private Vector2 previous,priorLift,exitLift;
    private bool ready;
    private float lastScale,lowering,projectedHeight,previousYaw,lastStep,sideSettle;
    internal float Grip{get;private set;}
    internal void Clear()
    {
        landing=default;ready=solved=false;Grip=lowering=lastStep=sideSettle=0;
        priorLift=exitLift=default;
        pins[0].Clear();pins[1].Clear();
    }

    // A camera sweep can carry the torso sideways over the loaded pad.
    // Keep the tangential part of the pin, but let it roll away before
    // the grounded toe would be dragged across the other Peet toe.
    private Vector2 ClearOtherPad(BonePose[] pose,Leg leg,Surface frame,Vector2 correction)
    {
        var other=Shape(pose,leg==legs[0]?legs[1]:legs[0]);
        Vector3 v=frame.Tip-other.Tip;
        float radius2=.155f*.155f-v.Y*v.Y;
        var r=new Vector2(v.X,v.Z);
        float length=r.Length();
        if(radius2<=0 || length<.0001f)return correction;
        var normal=r/length;
        float closing=-Vector2.Dot(correction,normal);
        if(closing<=0)return correction;
        float spare=Math.Max(0,length-MathF.Sqrt(radius2));
        if(spare>=closing+.02f)return correction;
        // Ease into contact over 20 mm, without snapping to an edge.
        float roll=Math.Min(.02f,spare);
        float keep=roll<=0?0:spare-roll+roll*MathF.Tanh((closing-spare+roll)/roll);
        return correction+normal*(closing-keep);
    }

    // Local quaternion interpolation can straighten a bent knee enough to
    // drag a swing pad through the floor. Compare the clearances of the two
    // actual moving sources. Keep one foot as the floor reference.
    internal Vector2 SwingClearance(BonePose[] a,BonePose[] b,in PoseSources sources)
    {
        var x=Features(a);var y=Features(b);
        float w=sources.Lateral;
        float contrast=(1-w)*(x.LeftHeight-x.RightHeight)+w*(y.LeftHeight-y.RightHeight);
        float hint=Math.Min(.064f,Math.Abs(contrast)*.85f)*sources.Entry.Strength;
        float air=0;
        if(sources.NativeSide)
        {
            float clear=Math.Min(Math.Min(x.LeftHeight,x.RightHeight),Math.Min(y.LeftHeight,y.RightHeight));
            air=Math.Clamp(clear,0,.045f)*sources.Entry.Strength;
        }
        return contrast>0?new(air+hint,air):new(air,air+hint);
    }

    internal void Project(BonePose[] p,in AnimationFrame frame,Quaternion parent,Vector2 position,float scale,bool cut,Vector2 liftHint)
    {
        float dt=frame.Input.Dt;
        var delta=ready?(position-previous)/scale:default;
        if(!ready || Math.Abs(lastScale-scale)>.012f || dt>.081f || delta.LengthSquared()>.69f ||
           frame.State.Group==Branch.Performance){Clear();delta=default;}
        previous=position;lastScale=scale;ready=true;Grip=0;
        if(frame.State.Group==Branch.Performance)
        {
            // The stride yields to a timed performance. A residual plant
            // can dip through the floor while the opening pose blends in.
            if(frame.Age<.18f)
            {
                float lift=Math.Clamp(.00125f-Support(p,Foot.Peet).Height,0,.018f);
                p[waist].Offset.Y+=lift*(1-Ease((frame.Age-.13f)/.05f));
            }
            return;
        }
        var root=p[waist].Rotation*p[pelvis].Rotation;
        float yaw=YawOf(parent,frame.Input.RigYaw);
        bool closing=landing.Span>0 && frame.Cause==Change.LateralStop && frame.Age<landing.Span;
        float progress=closing?frame.Age/landing.Span:0;
        if(closing)Absorb(p,progress);
        var support=Support(p,Foot.Peet);
        // Preserve the flight phase in running and sprinting. In an
        // interrupted walk or a brake bring support down smoothly.
        bool walk=frame.State.Gait==Gait.Walk || frame.State.Node==Node.Idle;
        bool impact=frame.State.Node is Node.Pivot or Node.Brake or Node.TurnStand or Node.Land;
        if(walk && liftHint!=default)
        {
            // If the two clips are on opposing feet, the anticipated
            // support may still be airborne. Wait for actual support.
            float other=liftHint.X>0?Shape(p,legs[1]).Floor(legs[1].Sole[0],Foot.Peet):
                Shape(p,legs[0]).Floor(legs[0].Sole[0],Foot.Peet);
            liftHint*=1-Ease((other-.0015f)/.009f);
        }
        // On a very short A/D tap, the angular join keeps the last
        // unprojected step. Retain the corresponding pad clearance as well,
        // then hand it off to the forward clip over the next few frames.
        if(cut)
        {
            exitLift=frame.Adaptive && frame.State.Node==Node.Stride && frame.Cause==Change.Resume?
                priorLift:default;
        }
        priorLift=liftHint;
        if(exitLift!=default)
        {
            if(frame.Age>=.067f || !frame.Adaptive || frame.Tree.Sources.Entry.Moving)exitLift=default;
            else liftHint=Vector2.Max(liftHint,exitLift*(1-Ease(frame.Age/.067f)));
        }
        // A walk normally keeps at least one foot planted. During a skip
        // let the retargeted sole clearance drive release, including at
        // blended edges. The normal floor projection still prevents sinking.
        float load=walk?1-frame.Tree.Skip.Weight():impact?frame.Warp.Impact:0;
        float settle=load*Math.Clamp(support.Height-.00125f,0,.018f);
        if(frame.State.Node==Node.Land && frame.Age<.086f)
        {
            // The held fall pose can place the toe a few mm above
            // its contact plane. Seat the receiving pad, then let the
            // regular solver release it as the stride rolls through.
            float contact=Math.Clamp(support.Height-.00125f,0,.018f);
            lowering=contact*(1-Ease((frame.Age-.046f)/.04f));
        }
        else if(!cut)lowering+=Math.Clamp(settle-lowering,-.48f*dt,.48f*dt);
        if(closing)
        {
            lowering=0;
            if(cut && solved)p[waist].Offset=landing.Start.Pelvis;
        }
        else p[waist].Offset.Y-=lowering;
        // A pole correction can lift the previous root beyond the raw
        // blend. Use the post-fit height for the next descent as well.
        bool sweeping=frame.State.Mode==PivotMode.Curve && frame.State.Gait==Gait.Sprint;
        // Releasing the previous foot's floor lift must not add another
        // downward impulse to the authored crouch, even on a coarse tick.
        if(solved && (sweeping && frame.Age<.32f ||
            frame.Adaptive && frame.State.Node==Node.Dash && frame.Age<.21f))
            p[waist].Offset.Y=Math.Max(p[waist].Offset.Y,projectedHeight-2.84f*dt);
        sideSettle=walk && frame.Tree.Sources.Entry.Moving?
            Math.Min(.070f,.128f*MathF.Sqrt(1-frame.Tree.Sources.Lateral)):
            cut || !frame.Adaptive?0:Math.Max(0,sideSettle-dt);
        float clearance=0;
        for(int side=0;side<legs.Length;side++)
        {
            var leg=legs[side];var pin=pins[side];var surface=Shape(p,leg);
            var hull=leg.Sole[0];
            float h=surface.Floor(hull,Foot.Peet);
            float targetFloor=side==0?liftHint.X:liftHint.Y;
            float rollHeight=targetFloor>0?Math.Max(h,targetFloor):h;
            if(closing)
            {
                pin.Clear();
                if(cut)
                {
                    leg.Entry=solved?chains[side]:Links.Read(p,leg);
                    leg.Entry.Restore(p,leg);
                }
                else RecoverLeg(p,side,root,surface,h,progress);
                float ground=Shape(p,leg).Floor(hull,Foot.Peet);
                clearance=Math.Max(clearance,.00125f-ground);
                if(side==landing.Loaded)Grip=1-Ease((progress-.55f)/.25f);
            }
            else
            {
                if(cut){pin.Retired=pin.Replanted=false;if(pin.Locked)pin.Age=Math.Min(pin.Age,.12f);}
                // A re-press may occur just after a stretched contact has
                // retired. Carry the patch which actually reached the floor
                // rather than the unreachable one requested by the old pin.
                if(cut || !frame.Adaptive)pin.Bridge=0;
                if(cut && frame.Adaptive && solved && frame.State.Node==Node.Stride && frame.Tree.Sources.Lateral<.01f &&
                   frame.Cause is Change.Shift or Change.Resume && !frame.Input.Travel.Active &&
                   pin.LastFloor is >=-.006f and <.010f && h<.018f && delta.LengthSquared()<.007f &&
                   Math.Abs(Wrap(previousYaw-yaw))<.33f)
                {
                    if(!pin.Locked || pin.Weight<.35f)
                    {
                        pin.Patch=pin.Last.Patch(hull,Foot.Peet,pin.LastFloor);
                        pin.Anchor=Rotate(pin.Last.Horizontal(pin.Patch),previousYaw);
                    }
                    pin.Angle=frame.Warp.Heading;
                    pin.Age=0;pin.Locked=true;
                    pin.Bridge=(1-Ease((Math.Max(h,pin.LastFloor)-.004f)/.014f))*
                        (1-Ease((delta.Length()-.035f)/.049f));
                }
                if(pin.Locked)pin.Anchor-=delta;
                if(rollHeight>.042f){pin.Locked=pin.Retired=false;pin.Age=pin.Bridge=0;}
                float bridge=pin.Bridge*(1-Ease((pin.Age-.018f)/.064f));
                // A slide can retire the old contact without the pad ever
                // going airborne. Give it exactly one new load at the cusp.
                var step=frame.Input.Travel;
                // Rebase the same material point once as the sprinting
                // heel rolls into the pivot. The first contact is still a
                // skid. Do not transfer its old, far-away anchor into the push.
                // A sub-millimetre grant may already round to a stationary
                // observed footstep. Use its receipt, not an exact clock edge.
                bool fixedStep=sweeping && step.Mode==Roll.Arc && step.Full &&
                    step.Elapsed<=SprintSweep.Push && (step.Elapsed>=SprintSweep.Load ||
                        step.Elapsed>SprintSweep.Load-.015f && step.Asked<.00001f) &&
                    frame.Motion.Speed<.14f;
                if(!pin.Replanted && fixedStep && side==(frame.State.Side==Side.Left?0:1) &&
                    frame.Tree.Root.Angle>=.94f && h is >-.14f and <.015f)
                {
                    pin.Patch=surface.Patch(hull,Foot.Peet,h);
                    pin.Anchor=Rotate(surface.Horizontal(pin.Patch),yaw)+pin.Correction;
                    pin.Angle=frame.Warp.Heading;
                    pin.Locked=pin.Replanted=true;pin.Retired=false;pin.Age=0;
                }
                if(!pin.Replanted && pin.Retired && step.Pivot && step.Gait==Gait.Sprint &&
                    step.Full && side==support.Side && h is >-.20f and <.013f &&
                    step.Elapsed-step.Envelope.Apex is >=-.025f and <=.045f)
                {pin.Retired=false;pin.Replanted=true;}
                if(!pin.Locked && !pin.Retired && rollHeight<.013f && h>-.20f)
                {
                    pin.Patch=surface.Patch(hull,Foot.Peet,h);
                    pin.Anchor=Rotate(surface.Horizontal(pin.Patch),yaw);
                    pin.Angle=frame.Warp.Heading;
                    pin.Locked=true;pin.Age=0;
                }
                float grip=0;
                var correction=Vector2.Zero;
                if(pin.Locked)
                {
                    pin.Age+=dt;
                    var miss=Rotate(pin.Anchor,-yaw)-surface.Horizontal(pin.Patch);
                    float gap=miss.Length();
                    float turn=Math.Abs(Wrap(frame.Warp.Heading-pin.Angle));
                    // A coarse frame can straddle the start of the push.
                    // Allow the last loaded sample another 18 mm of reach.
                    float max=fixedStep && pin.Replanted?.192f:impact?.174f:walk?.132f:.096f;
                    max+=.040f*bridge;
                    if(frame.Tree.Sources.Entry.Moving)max=walk?.093f:.143f;
                    // The real course can change by 90 degrees in one tick.
                    // Yield the unreachable part instead of yanking the old
                    // support back to the free pose while it is still loaded.
                    if(frame.Tree.Sources.Entry.Moving && turn<.85f && gap>max)
                    {
                        // Roll off the walking anchor before the incoming
                        // gait takes over, including a quick return to W.
                        float release=walk?Ease((frame.Tree.Sources.Lateral-.68f)/.26f):0;
                        float reachGap=max+(gap-max)*release;
                        miss*=reachGap/gap;gap=reachGap;
                        pin.Anchor=Rotate(surface.Horizontal(pin.Patch)+miss,yaw);
                    }
                    float roll=1-Ease((rollHeight-.009f)/.030f);
                    grip=roll*(1-Ease((gap-max)/(max*.98f)))*(1-Ease((turn-.85f)/.94f));
                    if(gap>max*2 || turn>1.80f)
                    {pin.Retired=true;pin.Locked=false;grip=0;}
                    // Let the ankle roll into the first recovery step
                    // rather than waiting for the toe to clear the floor.
                    if(rossi && frame.State.Node==Node.Land && frame.State.Gait!=Gait.Idle)
                    {
                        float push=frame.State.Gait switch
                        {Gait.Sprint=>.17f,Gait.Run=>.215f,_=>.31f};
                        grip*=1-Ease((frame.Age-push)/.095f);
                    }
                    correction=Limit(miss,max)*grip;
                }
                var reach=surface.Sole-p[waist].Offset;
                var axis=Axis(frame.Warp.Heading-yaw);
                float span=Vector2.Dot(Horizontal(reach),axis);
                correction+=axis*(span*(frame.Warp.Stride-1)*(1-grip));
                // A decelerating stride can span two source clocks. Keep
                // floor height, but let the pad roll across the ground.
                if(frame.GaitChange)
                {
                    float release=frame.State.Node==Node.Stride?Ease((frame.Age-.17f)/.32f):0;
                    correction*=.055f+.945f*release;
                }
                // Release the old contact at finite speed; do not jump from
                // maximum pin to zero when the new direction takes over.
                // An inertial handoff keeps the previous local pose for one
                // sample. Carry its IK vector too, then unwind it continuously.
                // Resolve the loaded pad before the slower release limiter, still
                // subject to reach, toe separation and joint speed limits.
                float maxRate=fixedStep && pin.Replanted?3.65f:impact?2.38f:2.75f;
                if(frame.Tree.Sources.Entry.Moving)maxRate=walk?1.98f:4.3f;
                // Both persistent vectors use fixed horizontal axes. A different
                // camera / skeleton yaw on the next callback must not rotate the
                // residual with the ankle. Never store a world-space position.
                if(!cut || bridge>0)
                {
                    float rate=cut?.65f*bridge:maxRate+.58f*bridge;
                    pin.Correction+=Limit(Rotate(correction,yaw)-pin.Correction,rate*dt);
                }
                pin.Weight=grip;Grip=Math.Max(Grip,grip);
                var xz=Rotate(pin.Correction,-yaw);
                if(xz.LengthSquared()>.00000001f)xz=ClearOtherPad(p,leg,surface,xz);
                float dy=h<.0007f?.00125f-h:grip*load*Math.Clamp(.0015f-h,-.013f,0);
                if(targetFloor>.0015f)dy=Math.Max(dy,targetFloor-h);
                if(Math.Abs(dy)>=.0001f || xz.LengthSquared()>=.00000004f)
                    Solve(p,leg,root,xz,dy);
            }
            var candidate=Links.Read(p,leg);
            if(solved && (frame.Age<.36f || frame.Tree.Sources.Entry.Moving))
            {
                float close=chains[side].Similarity(candidate);
                if(close<MathF.Cos(9.5f*dt))
                {
                    float speed=2*MathF.Acos(close)/dt;
                    float u=(19+4.5f*MathF.Tanh((speed-19)/4.5f))/speed;
                    chains[side].EaseTo(p,leg,candidate,u);
                    float gap=Shape(p,leg).Floor(hull,Foot.Peet);
                    if(gap<.0007f)Solve(p,leg,root,default,.00125f-gap);
                    candidate=Links.Read(p,leg);
                    // A near-straight Peet knee may change bend plane when
                    // the height projection solves again. Enforce continuity
                    // on the final chain, then lift both legs by the residual.
                    float dot=chains[side].Similarity(candidate);
                    const float poleRate=28;
                    if(dot<MathF.Cos(.5f*poleRate*dt))
                    {
                        float angle=2*MathF.Acos(dot);
                        chains[side].EaseTo(p,leg,candidate,poleRate*dt/angle);
                        candidate=Links.Read(p,leg);
                        clearance=Math.Max(clearance,.00125f-Shape(p,leg).Floor(hull,Foot.Peet));
                    }
                }
            }
            // A walk can switch direction just as the loaded knee starts
            // to bend. Carry the *solved* limb's motion over that contact,
            // without restarting the lock or adjusting the root trajectory.
            if(cut)
            {
                pin.AngularSpeed=0;
                if(solved && frame.Adaptive && frame.State.Gait==Gait.Walk &&
                   frame.Cause is Change.Lateral or Change.Resume or Change.Release &&
                   lastStep is >=.001f and <=.05f && pin.Weight>.04f && !closing)
                {
                    pin.Before=pin.Previous;
                    pin.Start=chains[side];
                    pin.Interval=lastStep;
                    pin.AngularSpeed=2*MathF.Acos(Math.Min(1,pin.Before.Similarity(pin.Start)))/lastStep;
                }
            }
            float settleTime=frame.Cause==Change.Release?.045f:.064f;
            if(pin.AngularSpeed>1 && frame.Age<settleTime && !closing)
            {
                float fade=.55f*Ease((pin.AngularSpeed-1)/5f)*(1-Ease(frame.Age/settleTime));
                float lead=Math.Min(.125f/pin.AngularSpeed,Math.Min(.021f,pin.Interval)+.015f*Damp(frame.Age,.015f));
                float oldHeight=Shape(p,leg).Floor(hull,Foot.Peet);
                pin.Before.EaseTo(p,leg,pin.Start,1+lead/pin.Interval);
                candidate.EaseTo(p,leg,Links.Read(p,leg),fade);
                // Don't fight a deep projection by lifting the other foot.
                float lift=.00125f-Shape(p,leg).Floor(hull,Foot.Peet);
                // Ease off when a projected knee would lift a supported
                // toe. Keep the unmodified stride's natural toe-off.
                float ratio=(lift-clearance)/.008f;
                if(oldHeight<.006f)
                    ratio=Math.Max(ratio,(.00125f-lift-oldHeight)/.001f);
                if(ratio>1)
                {
                    candidate.EaseTo(p,leg,Links.Read(p,leg),1/ratio);
                    lift=.00125f-Shape(p,leg).Floor(hull,Foot.Peet);
                }
                candidate=Links.Read(p,leg);
                clearance=Math.Max(clearance,lift);
            }
            // Even with a smooth blend, the IK bend plane can reverse in
            // one tick near full extension. Preserve the solved angular
            // velocity, with a bound on the change at the physical pad.
            if(sideSettle>0 && solved && lastStep is >=.002f and <=.041f && dt<.042f && !cut)
            {
                float ground=Shape(p,leg).Floor(hull,Foot.Peet);
                pin.Previous.EaseTo(p,leg,chains[side],1+Math.Min(dt/lastStep,1.4f));
                var prediction=Links.Read(p,leg);
                float difference=2*MathF.Acos(Math.Min(1,candidate.Similarity(prediction)));
                float blend=Ease(sideSettle/.066f)*Math.Min(.62f*MathF.Exp(-dt/.043f),.122f/Math.Max(.001f,difference));
                candidate.EaseTo(p,leg,prediction,blend);
                float height=Shape(p,leg).Floor(hull,Foot.Peet);
                float limit=ground<.012f?.0045f:.014f;
                if(Math.Abs(height-ground)>limit)
                    candidate.EaseTo(p,leg,prediction,blend*limit/Math.Abs(height-ground));
                candidate=Links.Read(p,leg);
            }
            if(frame.GaitChange && solved && frame.Age<.31f)
            {
                float angle=2*MathF.Acos(Math.Clamp(chains[side].Similarity(candidate),0,1));
                if(angle>12*dt)
                {
                    float cap=dt*(12+5*MathF.Tanh((angle/dt-12)/5));
                    chains[side].EaseTo(p,leg,candidate,cap/angle);
                    candidate=Links.Read(p,leg);
                    clearance=Math.Max(clearance,.00125f-Shape(p,leg).Floor(hull,Foot.Peet));
                }
            }
            pin.Previous=chains[side];
            chains[side]=candidate;
        }
        if(sideSettle>0)
        {
            // A relaxed knee must still leave a loaded pad on the floor.
            float gap=Support(p,Foot.Peet).Height;
            clearance=Math.Max(.00125f-gap,-.0045f);
        }
        p[waist].Offset.Y+=clearance;
        lastStep=solved?dt:0;
        previousYaw=yaw;
        projectedHeight=p[waist].Offset.Y;
        solved=true;
    }

    private void Solve(BonePose[] p,Leg l,Quaternion parent,Vector2 flat,float dy)
    {
        var dim=l.Offsets;
        Quaternion upper=parent*p[l.Hip].Rotation,mid=upper*p[l.Mid].Rotation;
        Quaternion shin=mid*p[l.Shin].Rotation,ankle=shin*p[l.Ankle].Rotation;
        var hp=p[waist].Offset+Vector3.Transform(dim[0],parent);
        var knee=hp+Vector3.Transform(dim[1],upper)+Vector3.Transform(dim[2],mid);
        var sole=knee+Vector3.Transform(dim[3],shin);
        var target=sole+new Vector3(flat.X,dy,flat.Y);
        float x=dim[1].Length(),bridge=dim[2].Length(),z=dim[3].Length(),reach=x+bridge+z;
        var ray=target-hp;
        float maxFlat=(reach-.003f)*(reach-.003f)-ray.Y*ray.Y;
        if(maxFlat>0 && flat.LengthSquared()>.00000001f)
        {
            var allowed=Limit(Horizontal(ray),MathF.Sqrt(maxFlat));
            target.X=hp.X+allowed.X;target.Z=hp.Z+allowed.Y;
        }
        float len=Vector3.Distance(hp,target);
        if(!(len>.06f && len<reach))
        {
            target=sole+new Vector3(0,Math.Max(0,dy),0);
            len=Vector3.Distance(hp,target);
            if(!(len>.06f && len<reach))return;
        }
        var axis=(target-hp)/len;
        var ua=Vector3.Transform(Vector3.UnitX,upper);
        var ub=Vector3.Transform(Vector3.UnitX,mid);
        var uc=Vector3.Transform(Vector3.UnitX,shin);
        var bend=ua-uc;
        bend-=axis*Vector3.Dot(axis,bend);
        if(bend.LengthSquared()<.0025f)
        {
            bend=-Vector3.Transform(Vector3.UnitY,mid);
            bend-=axis*Vector3.Dot(axis,bend);
        }
        if(bend.LengthSquared()<.0001f) return;
        var pole=Vector3.Normalize(bend);
        // Three links, the short knee member bisects the bend.
        float poly=4*x*z, r=2*bridge*(x+z), h=bridge*bridge+(x-z)*(x-z)-len*len;
        float t=MathF.Acos(Math.Clamp((MathF.Sqrt(Math.Max(0,r*r-4*poly*h))-r)/(2*poly),-1,1));
        float alpha=-MathF.Atan2((x-z)*MathF.Sin(t),(x+z)*MathF.Cos(t)+bridge);
        Vector3 Dir(float angle) => MathF.Cos(angle)*axis+MathF.Sin(angle)*pole;
        upper=Swing(ua,Dir(alpha+t))*upper;
        mid=Swing(ub,Dir(alpha))*mid;
        shin=Swing(uc,Dir(alpha-t))*shin;
        // Preserve foot world angle and toe bend. Only rotate the joints.
        p[l.Hip].Rotation=Quaternion.Normalize(Quaternion.Conjugate(parent)*upper);
        p[l.Mid].Rotation=Quaternion.Normalize(Quaternion.Conjugate(upper)*mid);
        p[l.Shin].Rotation=Quaternion.Normalize(Quaternion.Conjugate(mid)*shin);
        p[l.Ankle].Rotation=Quaternion.Normalize(Quaternion.Conjugate(shin)*ankle);
    }
}
