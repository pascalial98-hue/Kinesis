using System.Numerics;
using static Kinesis.MotionMath;
namespace Kinesis;

// Apply the small visual hip excursion around the already solved contacts.
// A link rotates from its CURRENT bend, not a reference-pose knee pole.
// Treat the short knee and upper leg as one vector so their local twist
// remains unchanged. Keep the paw's orientation as well as its endpoint.
internal sealed partial class ContactFit
{
    private readonly record struct Lever(Quaternion Thigh,Quaternion Shin,Vector3 Upper,Vector3 Lower,
        float Load,float Anchor,float Margin,float Radius,float Bias,float Rate);
    private static Lever MeasureLoad(BonePose[] p,Leg leg,Quaternion parent,float floor,float bias,float rate)
    {
        // The leg has to start reaching *before* it touches down. A narrow
        // band here made a foot travelling at 2 m/s arrest the pelvis in
        // one sample. Keep a long, gentle release through the free swing.
        float weight=1-Ease((floor-.016f)/.194f);
        if(weight==0)return default;
        var upper=parent*p[leg.Hip].Rotation;
        var mid=upper*p[leg.Mid].Rotation;
        var shin=mid*p[leg.Shin].Rotation;
        Vector3 a=Vector3.Transform(leg.Offsets[1],upper)+Vector3.Transform(leg.Offsets[2],mid);
        Vector3 b=Vector3.Transform(leg.Offsets[3],shin);
        float length=(a+b).Length();
        float margin=a.Length()+b.Length()-length;
        float radius=Vector3.Cross(a,b).Length()/length;
        float anchor=1-Ease((floor-.016f)/.165f);
        return new(upper,shin,a,b,weight,anchor,margin,radius,bias,rate);
    }

    // Constrain only the radial component. A nearly straight knee is
    // still free to swing across the stance, even if it cannot lengthen.
    // d(reach)/d(knee angle) = -(upper x lower)/reach. Bound the extra
    // bend in radians instead of switching off the entire pelvis offset.
    private static Vector3 Restrict(in Lever limb,Vector3 shift,float load=1,bool soft=true)
    {
        if(load<.0001f)return shift;
        var limbAxis=limb.Upper+limb.Lower;
        var goal=limbAxis-load*shift;
        float length=goal.Length();
        float delta=length-limbAxis.Length();
        // Carry the previous small bend when the animation is passing
        // quickly through full extension. Zero remains feasible at all
        // times, including a free foot suddenly taking a second contact.
        float angle=Math.Clamp(limb.Rate+(delta>0?limb.Bias:-limb.Bias),.001f,.021f);
        // The authored knee pole may change sides near full extension.
        // Suppress only the extra angular bias around that crossing.
        float cap=limb.Radius*angle*(.036f+.964f*Ease((limb.Margin-.003f)/.016f));
        cap=Math.Max(.0000001f,Math.Min(cap,.73f*limb.Margin));
        float room=cap*(soft?.55f:1);
        float excess=Math.Abs(delta)-room;
        if(excess<=0)return shift;
        float correction=excess*excess/(excess+cap-room);
        return shift+(MathF.CopySign(correction,delta)/(load*length))*goal;
    }

    private static bool Compensate(BonePose[] p,Leg leg,Quaternion parent,in Lever limb,Vector3 shift)
    {
        if(limb.Load==0)return true;
        var a=limb.Upper;var b=limb.Lower;
        if(limb.Load<1)
            shift=Restrict(limb,shift,limb.Load,false);
        var reach=a+b-limb.Load*shift;
        float length=reach.Length();
        if(length<.06f)return false;
        var axis=reach/length;
        float abscissa=(a.LengthSquared()-b.LengthSquared()+length*length)/ (2*length);
        float height2=a.LengthSquared()-abscissa*abscissa;
        var bend=a-(a+b)*(Vector3.Dot(a,a+b)/(a+b).LengthSquared());
        var pole=bend-Vector3.Dot(bend,axis)*axis;
        Quaternion q0,q1;
        if(pole.LengthSquared()<.000001f || height2<=.000001f)
        {
            if(Math.Abs(length-(a+b).Length())>.000025f)return false;
            // At full extension the pole has no defined direction.
            q0=q1=Swing(Vector3.Normalize(a+b),axis);
        }
        else
        {
            var thigh=axis*abscissa+Vector3.Normalize(pole)*MathF.Sqrt(height2);
            q0=Swing(Vector3.Normalize(a),Vector3.Normalize(thigh));
            q1=Swing(Vector3.Normalize(b),Vector3.Normalize(reach-thigh));
        }
        if(q0.W<.998f || q1.W<.998f)return false;
        var shin=q1*limb.Shin;
        var upper=q0*limb.Thigh;
        var mid=upper*p[leg.Mid].Rotation;
        var ankle=limb.Shin*p[leg.Ankle].Rotation;
        p[leg.Hip].Rotation=Quaternion.Normalize(Quaternion.Conjugate(parent)*upper);
        p[leg.Shin].Rotation=Quaternion.Normalize(Quaternion.Conjugate(mid)*shin);
        p[leg.Ankle].Rotation=Quaternion.Normalize(Quaternion.Conjugate(shin)*ankle);
        return true;
    }

    private static float BendBias(in Lever limb,Vector3 shift)
    {
        if(limb.Load==0 || limb.Radius<.002f)return 0;
        var axis=limb.Upper+limb.Lower;
        if(limb.Load<1)shift=Restrict(limb,shift,limb.Load,false);
        return Math.Clamp(((axis-limb.Load*shift).Length()-axis.Length())/limb.Radius,-.021f,.021f);
    }

    internal Vector3 Transfer(BonePose[] p,in LegDescriptor feet,Vector3 desired,float dt,ref Vector2 bend)
    {
        if(desired.LengthSquared()<1e-12f || !feet.Usable)return default;
        var root=p[waist].Rotation*p[pelvis].Rotation;
        var left=legs[0];var right=legs[1];
        var a=MeasureLoad(p,left,root,feet.LeftHeight,bend.X,.61f*dt);
        var b=MeasureLoad(p,right,root,feet.RightHeight,bend.Y,.61f*dt);
        bend=default;
        // The pelvis carries momentum across an airborne stride, even
        // though neither pad is constrained at the apex.
        var shift=desired;
        if(a.Anchor>0)shift=Vector3.Lerp(shift,Restrict(a,shift),a.Anchor);
        if(b.Anchor>0)shift=Vector3.Lerp(shift,Restrict(b,shift),b.Anchor);
        // Nearer contact takes priority over a foot in free swing. When
        // both are planted, intersect the two feasible reach intervals.
        if(a.Anchor>.9f || b.Anchor>.9f)
        {
            for(int j=0;j<3;j++)
            {
                var last=shift;
                if(a.Anchor>.9f)shift=Vector3.Lerp(shift,Restrict(a,shift,1,false),Ease((a.Anchor-.9f)*10));
                if(b.Anchor>.9f)shift=Vector3.Lerp(shift,Restrict(b,shift,1,false),Ease((b.Anchor-.9f)*10));
                if((shift-last).LengthSquared()<1e-12f)break;
            }
        }
        if(shift.LengthSquared()<1e-12f)return default;
        var l=Links.Read(p,left);var r=Links.Read(p,right);
        var origin=p[waist].Offset;
        for(int attempt=0;attempt<3;attempt++,shift*=.5f)
        {
            if(Compensate(p,left,root,a,shift) && Compensate(p,right,root,b,shift))
            {
                p[waist].Offset=origin+shift;
                float gap=Support(p,Foot.Peet).Height;
                // A few Peet pad vertices span the shin. Protect these
                // even when the ankle itself is exactly back on target.
                float lift=Math.Max(0,Math.Min(.00085f,Math.Min(feet.LeftHeight,feet.RightHeight))-gap);
                if(lift<=.0006f)
                {
                    p[waist].Offset.Y+=lift;
                    bend=new(BendBias(a,shift),BendBias(b,shift));
                    return p[waist].Offset-origin;
                }
            }
            p[waist].Offset=origin;
            l.Restore(p,left);r.Restore(p,right);
        }
        return default;
    }
}
