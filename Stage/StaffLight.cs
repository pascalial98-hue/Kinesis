using System.Numerics;
using static Kinesis.MotionMath;

namespace Kinesis;

// One lens and a fixed pool of short-lived parcels of air. Only a newborn
// parcel samples the moving emitter. Neither camera ticks nor the pose loop
// reset a particle. Flight time also stops the entire system in GPose.
internal sealed class StaffLight
{
    private const int Particles=48;
    internal const int Capacity=1+3+Particles;
    private static readonly Vector3 Mint=new(.20f,1,.73f),Jade=new(.10f,.89f,.74f),
        Ice=new(.39f,.94f,1),Pearl=new(.72f,1,.91f);
    private readonly record struct Socket(Vector3 Centre,Vector3 Axis,Vector3 Side,Vector3 Up);
    private readonly record struct Birth(int Generation,Socket Socket,Vector3 Drift);
    private readonly Birth[] births=new Birth[Particles];
    private Socket previous;
    private Vector3 position;
    private float time;
    private int serial;
    private bool valid,photo;

    // Stable per-emitter and per-birth variation, without a random stream
    // shared with another kit or any allocations on the drawing path.
    private static float Noise(int seed)
    {
        uint x=unchecked((uint)seed*747796405u+2891336453u);
        x=unchecked(((x>>((int)(x>>28)+4))^x)*277803737u);
        return ((x>>22)^x)/4294967296f;
    }
    private static Socket Between(in Socket a,in Socket b,float t)=>new(
        Vector3.Lerp(a.Centre,b.Centre,t),Vector3.Lerp(a.Axis,b.Axis,t),
        Vector3.Lerp(a.Side,b.Side,t),Vector3.Lerp(a.Up,b.Up,t));

    internal int Emit(DrawPart[] items,int start,in Matrix4x4 mount,Quaternion camera,in StagePose pose)
    {
        var flight=pose.Time.Aerial;
        float alpha=flight.Opacity*flight.Weight*(1-Ease((flight.Release*60-10)/14));
        if(alpha<.002f)return start;
        var rod=Vector3.TransformNormal(Vector3.UnitY,mount);
        float size=rod.Length();
        if(!(size is >.01f and <12))return start;
        var eye=Vector3.Transform(Vector3.UnitZ,camera);
        var right=Vector3.Transform(Vector3.UnitX,camera);
        var vertical=Vector3.Transform(Vector3.UnitY,camera);
        var hub=Vector3.Transform(new(.018f,.781f,.002f),mount);
        var rear=Vector3.Transform(new(.027f,.956f,0),mount);
        float age=flight.Age;
        float light=.96f+.04f*MathF.Sin(age*5.7f);
        float launch=1-Ease((age-.08f)/.34f);

        void Stamp(LightKind kind,Vector3 p,Vector3 x,Vector3 y,float width,float height,
            Vector3 tint,float intensity,float phase=0)
        {
            if(intensity*alpha<.001f)return;
            x*=size*width;y*=size*height;
            var m=new Matrix4x4(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,eye.X,eye.Y,eye.Z,0,p.X,p.Y,p.Z,1);
            items[start++]=new(-1,6,m,new(tint,Math.Min(1,intensity*alpha)),kind,phase);
        }

        // Only the tiny lens and the two halos stay on the staff.
        var shine=hub+eye*(size*.043f);
        float diameter=.39f+.065f*launch;
        Stamp(LightKind.Halo,shine,right,vertical,diameter,diameter,Mint,.78f*light);
        Stamp(LightKind.Flare,shine,right,vertical,.19f,.16f,Pearl,.955f*light);
        Stamp(LightKind.Halo,rear+eye*(size*.018f),right,vertical,.26f,.26f,Jade,.63f*light);

        // In play, emit in world space. With a photo copy, simulate relative
        // to its root so moving a paused actor moves the entire frozen cloud.
        var toWorld=Matrix4x4.Identity;
        var fromWorld=Matrix4x4.Identity;
        if(pose.Photo)
        {
            toWorld=pose.Root;
            if(!Matrix4x4.Invert(toWorld,out fromWorld))return start;
        }
        var nozzle=mount*fromWorld;
        var now=new Socket(Vector3.Transform(new(.022f,.891f,0),nozzle),
            Vector3.TransformNormal(Vector3.UnitY,nozzle),Vector3.TransformNormal(Vector3.UnitX,nozzle),
            Vector3.TransformNormal(Vector3.UnitZ,nozzle));
        var centre=pose.Root.Translation;
        var movement=centre-position;
        float dt=age-time;
        bool reset=!valid || serial!=flight.Serial || photo!=pose.Photo || dt<0 || dt>.25f ||
            !photo && movement.LengthSquared()>MathF.Pow(.42f+12*Math.Max(dt,0),2);
        movement.Y=0;
        // Preserve bobbing at emission. Do not transfer seat velocity to
        // free vapour, or count both player travel and the full jet speed.
        var velocity=reset || pose.Photo || dt<.0001f?default:Limit(movement/dt,10);
        float speed=velocity.Length()/size;
        for(int i=0;i<Particles;i++)
        {
            bool haze=i<7, wisp=i>=7 && i<19, dust=i>=19 && i<42;
            float life=.144f+.136f*Noise(i+91);
            float line=age/life+Noise(i+37);
            int generation=(int)line;
            float u=line-generation;
            float seconds=life*u;
            int seed=unchecked(i*193+generation*941);
            ref var born=ref births[i];
            if(reset || born.Generation!=generation)
            {
                float blend=reset || dt<=0?1:Unit(1-seconds/dt);
                var socket=Between(previous,now,blend);
                float jet=4.7f+2.45f*Noise(seed+5);
                var drift=socket.Axis*(jet-Math.Min(jet,.84f*speed))+.16f*velocity;
                born=new(generation,socket,drift);
            }
            if(seconds>age)continue;
            var s=born.Socket;
            // Expand, rise and curl independently on both sides of the lens.
            float sign=(i&1)==0?1:-1;
            float theta=Noise(seed+1)*MathF.Tau+sign*u*(.65f+1.05f*Noise(seed+2));
            var (sn,cs)=MathF.SinCos(theta);
            var radial=s.Side*cs+s.Up*sn;
            float fan=.145f+.34f*Noise(seed+3);
            float radius=.019f+(.030f+.075f*Noise(seed+4))*(1-u)+u*(.62f+.38f*u)*fan;
            var point=s.Centre+s.Axis*(Noise(seed+9)*.14f-.075f)+born.Drift*seconds+
                      radial*radius+Vector3.UnitY*(s.Axis.Length()*.135f*u*u);
            var centreWorld=Vector3.Transform(point,toWorld);
            var dir=Vector3.TransformNormal(s.Axis+radial*(fan*.9f)+
                (s.Up*cs-s.Side*sn)*(.16f*sign*u),toWorld);
            var plane=dir-eye*Vector3.Dot(dir,eye);
            float projected=plane.Length()/size;
            var along=projected>.001f?Vector3.Normalize(plane):right;
            var normal=Vector3.Cross(eye,along);
            float pulse=Ease(u/.122f)*(1-Ease((u-.21f)/.79f));
            float a=.74f+.26f*Noise(seed+6);
            float scale=.72f+.50f*Noise(seed+7);
            var tint=Vector3.Lerp(i%3==0?Ice:Jade,Mint,Noise(seed+8));
            if(haze)
            {
                float d=(.25f+.18f*u)*scale;
                Stamp(LightKind.Mist,centreWorld,along,normal,d*1.18f,d,tint,.24f*pulse,seconds*1.2f+i*.733f);
            }
            else if(wisp)
            {
                float len=scale*(.045f+.158f*Unit(projected))*(.76f+.42f*u);
                Stamp(LightKind.Wisp,centreWorld,along,normal,len,.052f*scale,tint,.80f*pulse*a,sign*(.48f+.44f*Noise(seed+11)));
            }
            else if(dust)
            {
                float d=.045f*scale;
                Stamp(LightKind.Sparks,centreWorld,along,normal,d*(1+.88f*Unit(projected)),d,
                    Vector3.Lerp(tint,Pearl,.32f),.99f*pulse*a);
            }
            else
            {
                float d=(.066f+.04f*Noise(seed+10))*scale;
                Stamp(LightKind.Flare,centreWorld,right,vertical,d,d,Vector3.Lerp(tint,Pearl,.42f),
                    pulse*(.75f+.25f*MathF.Cos(u*8+i)));
            }
        }
        previous=now;position=centre;time=age;serial=flight.Serial;photo=pose.Photo;valid=true;
        return start;
    }
}
