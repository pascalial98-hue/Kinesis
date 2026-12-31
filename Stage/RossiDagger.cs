using System.Numerics;

namespace Kinesis;

// The ring is the source-space pivot. The wrist is used only as the moving
// reference for the calibrated path, including the finger spin and toss.
internal sealed class RossiDagger
{
    private readonly Prop prop;
    private readonly Quaternion[] wrist;
    internal readonly int Middle;
    private const int Lead=10;
    internal bool Near(float f)=>f>=prop.Start-Lead && f<prop.Start+prop.Keys.Length+Lead;
    internal RossiDagger(MotionBank bank,Prop actor)
    {
        prop=actor;
        Middle=Array.FindIndex(bank.Joints,j=>j.Index==83);
        int[] chain=Array.ConvertAll(new[]{1,4,11,22,35,48,60,65},i=>Array.FindIndex(bank.Joints,j=>j.Index==i));
        if(Middle<0 || chain.Any(i=>i<0) || actor.Keys.Length!=507 ||
           actor.Start<Lead || actor.Start+actor.Keys.Length+Lead>bank.Theatre.Story.Frames)
            throw new InvalidDataException("Rossi SP01 dagger channels");
        var story=bank.Theatre.Story;
        wrist=new Quaternion[actor.Keys.Length+2*Lead];
        for(int j=0;j<wrist.Length;j++)
        {
            var q=Quaternion.Identity;
            int offset=(j+actor.Start-Lead)*story.Stride;
            foreach(int slot in chain)q*=story.Rotations[0][offset+slot];
            wrist[j]=Quaternion.Normalize(q);
        }
    }
    private Quaternion Reference(float t)
    {
        float u=Math.Clamp(t+Lead,0,wrist.Length-1);
        int i=Math.Min((int)u,wrist.Length-2);
        return Quaternion.Slerp(wrist[i],wrist[i+1],u-i);
    }
    private Vector3 Wrist(float u)
    {
        u=Math.Clamp(u,0,prop.Keys.Length-1);
        int i=Math.Min((int)u,prop.Keys.Length-2);
        return Vector3.Lerp(prop.Keys[i].Right,prop.Keys[i+1].Right,u-i);
    }

    internal bool Sample(in StagePose pose,float wristFrame,out Matrix4x4 mount,out Vector3 shift,out float opacity)
    {
        mount=default;shift=default;opacity=0;
        float f=pose.Time.Frame-prop.Start;
        if(!(f>=0 && f<prop.Keys.Length-1))return false;
        int i=(int)f;
        float x=f-i;
        ref readonly var a=ref prop.Keys[i];
        ref readonly var b=ref prop.Keys[i+1];
        opacity=float.Lerp(a.Alpha,b.Alpha,x);
        if(opacity<.008f)return false;
        var q=Quaternion.Slerp(a.Q,b.Q,x);
        var centre=Vector3.Lerp(a.P,b.P,x);
        var scale=Vector3.Lerp(a.Scale,b.Scale,x);
        var hand=Vector3.Lerp(a.Right,b.Right,x);
        // The independent renderer has the exact pose. A native placement
        // can be a tick ahead. Transport only the observed rig difference.
        float measured=wristFrame<0?f:wristFrame-prop.Start;
        var delta=pose.Right-Wrist(measured);
        if(delta.LengthSquared()<.36f)
        {
            float hold=1-MotionMath.Ease((f-253)/7)*MotionMath.Ease((306-f)/7);
            shift=delta;
            float size=pose.HandSize is >=.83f and <=1.23f?pose.HandSize:1;
            var live=pose.RightRotation;
            if(live.LengthSquared() is >.9f and <1.1f)
            {
                var correction=Quaternion.Normalize(live*Quaternion.Conjugate(Reference(measured)));
                var turn=Quaternion.Slerp(Quaternion.Identity,correction,hold);
                var offset=centre-hand;
                shift+=Vector3.Transform(offset*float.Lerp(1,size,hold),turn)-offset;
                q=Quaternion.Normalize(turn*q);
                scale*=size;
            }
        }
        mount=Matrix4x4.CreateScale(scale)*Matrix4x4.CreateFromQuaternion(q)*
              Matrix4x4.CreateTranslation(centre+shift)*pose.Root;
        return float.IsFinite(mount.Translation.LengthSquared());
    }
}
