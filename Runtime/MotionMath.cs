using System.Numerics;

namespace Kinesis;

// World axes match the observation stream: +Y up, yaw zero along +Z.
// All positions used for fitting are differences in the local horizontal plane.
internal static class MotionMath
{
    internal const float Rad=MathF.PI/180f;
    internal const float Deg=1/Rad;
    internal static float Wrap(float a)=>MathF.IEEERemainder(a,MathF.Tau);
    internal static float Unit(float x)=>Math.Clamp(x,0,1);
    internal static float Ease(float x){x=Unit(x);return x*x*(3-2*x);}
    internal static float Damp(float dt,float time)=>1-MathF.Exp(-dt/time);
    internal static float Frac(float x)=>x-MathF.Floor(x);
    internal static float PhaseError(float a,float b)=>Frac(a-b+.5f)-.5f;
    internal static Vector2 Axis(float yaw)=>new(MathF.Sin(yaw),MathF.Cos(yaw));
    internal static float Bearing(Vector2 axis)=>MathF.Atan2(axis.X,axis.Y);
    internal static Vector2 Rotate(Vector2 v,float yaw)
    {
        var (s,c)=MathF.SinCos(yaw);
        return new(c*v.X+s*v.Y,c*v.Y-s*v.X);
    }
    internal static Quaternion Yaw(float yaw)=>Quaternion.CreateFromAxisAngle(Vector3.UnitY,yaw);
    internal static Vector3 XZ(Vector2 axis)=>new(axis.X,0,axis.Y);
    internal static Vector2 Horizontal(Vector3 v)=>new(v.X,v.Z);
    internal static float YawOf(Quaternion q,float fallback)
    {
        var f=Vector3.Transform(Vector3.UnitZ,q);
        return f.X*f.X+f.Z*f.Z is >.4f and <1.18f?MathF.Atan2(f.X,f.Z):fallback;
    }
    internal static Vector3 Log(Quaternion q)
    {
        if(q.W<0)q=-q;
        var v=new Vector3(q.X,q.Y,q.Z);
        float len=v.Length();
        return len<1e-6f?2*v:v*(2*MathF.Atan2(len,q.W)/len);
    }
    internal static Quaternion Exp(Vector3 v)
    {
        float len=v.Length();
        return len<1e-6f?Quaternion.Normalize(new Quaternion(.5f*v,1)):Quaternion.CreateFromAxisAngle(v/len,len);
    }
    internal static Vector3 Limit(Vector3 v,float max)
    {
        float n=v.LengthSquared();
        if(!float.IsFinite(n))return default;
        return n>max*max?v*(max/MathF.Sqrt(n)):v;
    }
    internal static Vector2 Limit(Vector2 v,float max)
    {
        float n=v.LengthSquared();
        if(!float.IsFinite(n))return default;
        return n>max*max?v*(max/MathF.Sqrt(n)):v;
    }
    internal static float Nominal(this Gait g)=>g switch {Gait.Walk=>2.4f,Gait.Run=>6f,Gait.Sprint=>7.8f,_=>0};
    internal static float Period(this Gait g)=>g switch{Gait.Walk=>64f/60,Gait.Run=>40f/60,Gait.Sprint=>.7f/1.30f,_=>2};
}
