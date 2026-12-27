using System.Numerics;
using static Kinesis.MotionMath;
using static System.Numerics.Vector3;

namespace Kinesis;

// SP03. The blade points along mesh +Y, from the thumb towards the little finger.
// Its pivot is off the handle centreline. Use the closed hand as the socket.
internal sealed class KelubiGrip
{
    private const int Start=4706;
    internal const int First=Start+216,Free=Start+900;
    internal const int Lead=10;
    internal static readonly Vector3 Offset=new(.052f,-.007f,.0315f);
    internal static readonly Quaternion Grip=Quaternion.CreateFromAxisAngle(UnitZ,8*Rad)*
        Quaternion.CreateFromAxisAngle(UnitY,10*Rad)*Quaternion.CreateFromAxisAngle(UnitX,-7.5f*Rad);
    // Measured cutting angle in the original wrist space. Centre the cutting
    // edge over the lid and stop 10 mm higher to clear the base of the can.
    private static readonly Quaternion Cut=Quaternion.Normalize(new(.073317f,.012996f,.263295f,.961837f));
    private static readonly Vector3 CuttingOrigin=new Vector3(.05244f,-.00480f,.02498f)+Transform(new Vector3(.009f,-.010f,-.002f),Cut);
    private static readonly Quaternion Turn=Quaternion.Normalize(Cut*Quaternion.Conjugate(Grip));
    private readonly int[] slot=new int[105];
    private readonly Quaternion[] wrists=new Quaternion[Free-First+2*Lead+1];
    private readonly Vector3[] shifts=new Vector3[Free-First+2*Lead+1];

    internal KelubiGrip(MotionBank bank)
    {
        Array.Fill(slot,-1);
        for(int i=0;i<bank.Joints.Length;i++)slot[bank.Joints[i].Index]=i;
        // Forecast only the change in orientation, never reuse the previous
        // actor's rotation when the native renderer submits a later frame.
        var clip=bank.Theatre.Story;
        if(clip.Frames<=Free+Lead || new[]{1,4,11,22,34,35,47,48,59,60,64,65,75,77,79,81,83,91,93,95,97,99}.Any(b=>slot[b]<0))
            throw new InvalidDataException("Kelubi SP03 grip channels");
        ReadOnlySpan<int> chain=[1,4,11,22,35,48,60,65];
        for(int i=0;i<wrists.Length;i++)
        {
            int f=First-Lead+i;
            var q=Quaternion.Identity;
            foreach(int b in chain)q*=clip.Rotations[0][f*clip.Stride+slot[b]];
            float weight=Contact(f);
            shifts[i]=Transform(CuttingOrigin-Transform(Offset,Turn),q)*weight;
            wrists[i]=Quaternion.Normalize(q*Quaternion.Slerp(Quaternion.Identity,Turn,weight));
        }
    }
    internal static float Contact(float f)=>Ease((f-Start-401)/30)*Ease((Start+482-f)/24);
    internal static float Held(float f)=>Ease((Free-f)/7);
    internal static float HandScale(float length)=>length is >.054f and <.102f?Math.Clamp(length/.07539f,.83f,1.23f):1;
    internal int Middle=>slot[83];
    internal Vector3 Shift(int f)=>f>=First && f<Free?shifts[f-First+Lead]:default;
    internal Quaternion Wrist(float f)
    {
        float u=Math.Clamp(f-First+Lead,0,wrists.Length-1);
        int i=Math.Min((int)u,wrists.Length-2);
        return Quaternion.Slerp(wrists[i],wrists[i+1],u-i);
    }

    // Return the difference between the live and reference arm in chest space.
    // Both grips keep the original separation during the puncture, even on a
    // wider body. The shoulder itself and the hand holding the can stay put.
    private Vector3 ArmDelta(BonePose[] p,int s,float ratio)
    {
        var collar=p[slot[34+s]];var upper=p[slot[47+s]];
        var lower=p[slot[59+s]];var hand=p[slot[64+s]];
        var delta=hand.Offset-.211174f*ratio*UnitX;
        delta=Transform(delta,lower.Rotation)+lower.Offset-.249206f*ratio*UnitX;
        delta=Transform(delta,upper.Rotation)+upper.Offset-ShoulderFit.Lever(s)*ratio;
        return Transform(delta,collar.Rotation)+collar.Offset-new Vector3(.02773f,-.005676f,s==0?.023718f:-.023718f)*ratio;
    }
    private static Quaternion Swing(Vector3 from,Vector3 to)
    {
        var a=Normalize(from);var b=Normalize(to);
        return Quaternion.Normalize(new(Cross(a,b),1+Dot(a,b)));
    }
    private void Reach(BonePose[] p,float weight,float ratio)
    {
        ref var upper=ref p[slot[48]];
        ref var lower=ref p[slot[60]];
        ref var hand=ref p[slot[65]];
        var shoulder=p[slot[35]].Rotation;
        var u=upper.Rotation;var v=u*lower.Rotation;var w=v*hand.Rotation;
        var a=Transform(lower.Offset,u);var b=Transform(hand.Offset,v);
        if(!(a.Length() is >.14f and <.45f && b.Length() is >.12f and <.4f))return;
        float size=HandScale(p[Middle].Offset.Length()/ratio);
        var shift=Transform(CuttingOrigin-Transform(Offset*size,Turn),w)*ratio+
            Transform(ArmDelta(p,0,ratio)-ArmDelta(p,1,ratio),Quaternion.Conjugate(shoulder));
        var reach=a+b+Limit(shift,.072f*ratio)*weight;
        float len=reach.Length();
        if(!(len>.06f && len<a.Length()+b.Length() && (a+b).LengthSquared()>.0001f))return;
        var axis=reach/len;
        float along=(a.LengthSquared()-b.LengthSquared()+len*len)/(2*len);
        float height=a.LengthSquared()-along*along;
        var bend=a-ProjectAlong(a,a+b);
        var pole=bend-axis*Dot(bend,axis);
        if(!(height>1e-6f && pole.LengthSquared()>1e-6f))return;
        var elbow=axis*along+Normalize(pole)*MathF.Sqrt(height);
        var du=Swing(a,elbow);var dv=Swing(b,reach-elbow);
        if(!(du.W>.96f && dv.W>.96f))return;
        upper.Rotation=Quaternion.Normalize(du*u);
        var forearm=Quaternion.Normalize(dv*v);
        lower.Rotation=Quaternion.Normalize(Quaternion.Conjugate(upper.Rotation)*forearm);
        hand.Rotation=Quaternion.Normalize(Quaternion.Conjugate(forearm)*w*Quaternion.Slerp(Quaternion.Identity,Turn,weight));
        // The cuff follows part of the wrist twist, as in the rest of this clip.
        ref var cuff=ref p[slot[75]];
        cuff.Rotation=Quaternion.Normalize(cuff.Rotation*Quaternion.Slerp(Quaternion.Identity,Turn,.35f*weight));
        static Vector3 ProjectAlong(Vector3 v,Vector3 n)=>n*(Dot(v,n)/n.LengthSquared());
    }
    internal void Fit(BonePose[] p,float frame,float ratio,float layer)
    {
        if(!(frame>=First && frame<Free && layer>0 && ratio>0))return;
        float weight=Contact(frame)*layer;
        if(weight>0)Reach(p,weight,ratio);
        float close=Ease((frame-First)/10)*Ease((Free-5-frame)/17)*layer;
        if(close<=0)return;
        void Curl(int id,float degrees)
        {
            ref var q=ref p[slot[id]].Rotation;
            q=Quaternion.Normalize(q*Quaternion.CreateFromAxisAngle(UnitZ,degrees*Rad*close));
        }
        Curl(77,7);Curl(83,9);Curl(81,7);Curl(79,5);
        Curl(91,2);Curl(97,2);Curl(95,2);Curl(93,2);Curl(99,-4);
    }
}
