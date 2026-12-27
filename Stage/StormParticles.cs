using System.Numerics;
using static System.MathF;
using static Kinesis.MotionMath;

namespace Kinesis;

internal sealed partial class StormLight
{
    // Page indices in the single-channel sheet. The last three sources
    // are four-frame sheets, each with a different layout.
    private const int Thin=0,Hair=1,Ring=2,Thread=3,Branch=4,Slice=8,Vapour=12;
    private void ThreadAlong(int tile,Vector3 a,Vector3 b,float height,Vector3 hue,float strength)
    {
        if(!(strength>.003f))return;
        var delta=b-a;
        float length=delta.Length();
        if(!(length>size*.031f))return;
        var w=Vector3.Cross(eye,delta);
        float projected=w.Length();
        // Fade a foreshortened thread instead of turning it into a sheet.
        var fall=Ease(projected/(.38f*length));
        Stamp(LightKind.Filament,Sheet,(a+b)*.5f,delta,UnitOr(w,up)*(height*size),hue,strength*fall,tile);
    }
    private void Cloud(int tile,Vector3 centre,float width,float height,float angle,Vector3 hue,float power)
    {
        var u=across*Cos(angle)+up*Sin(angle);
        var v=up*Cos(angle)-across*Sin(angle);
        Stamp(LightKind.Filament,Sheet,centre,u*(size*width),v*(size*height),hue,power,tile);
    }
    private void Dust(Vector3 centre,Vector3 velocity,float width,Vector3 hue,float power,int seed)
    {
        if(!(power>.003f))return;
        var along=UnitOr(velocity-eye*Vector3.Dot(eye,velocity),across);
        var normal=Vector3.Cross(eye,along);
        float aspect=.78f+Random(seed+7)*1.19f;
        Stamp(LightKind.SparkDust,Sheet,centre,along*(size*width*aspect),normal*(size*width),
            hue,power,Random(seed+2));
    }

    private void Drift(in AerialFrame a,float energy,float height,float sign)
    {
        // Reconstruct each mote at its own birth time on the travelled path.
        // Independent clocks survive hairpins, audio loops and paused GPose.
        // The old side of the wake never borrows a new camera heading.
        var sky=Vector3.UnitY;
        float leave=Max(0,a.Release);
        for(int i=0;i<83;i++)
        {
            int slot=i*127+31;
            float cycle=.24f+.24f*Random(slot);
            float q=t/cycle+Random(slot+1);
            float u=Fract(q),since=cycle*u,born=t-since;
            if(born<.044f || since<leave)continue;
            int seed=slot+((int)q*7901);
            float glow=Ease(u*7)*(1-Ease((u-.29f)/.71f))*(.63f+.37f*Random(seed+2));
            if(glow<.012f)continue;
            int cursor=0;
            Vector3 start=Previous(since,ref cursor,out var side);
            Vector3 direction=new(-side.Z,0,side.X);
            float band=sign*(.236f*Sin(6.17f*born)+.152f*Sin(12.8f*born+.8f)+.052f*Sin(5.1f*born-1.11f));
            float h=height-.039f+.101f*Sin(6.73f*born+1.12f);
            bool low=i%6==0;
            float cross=(Random(seed+3)-.5f)*2;
            float lift=Random(seed+4);
            float drift=.10f+u*(.27f+.48f*Random(seed+5));
            float z=low?.031f+lift*.18f*u:Max(.06f,h+(lift-.4f)*(.10f+u*1.12f)-u*u*.21f);
            var p=start+size*(side*(band*Ease((born-.11f)/.135f)+cross*drift)+sky*z+
                direction*(u*.28f*Random(seed+6)));
            var v=side*(cross*.84f)+sky*(low?.12f:lift-.35f-.43f*u)+direction*.36f;
            var hue=i%11==6?Scarlet:i%4==0?Pearl:Green;
            float w=(.015f+.031f*Random(seed+7))*(1-.29f*u);
            float pulse=glow*energy*(.72f+.28f*Sin(born*44+u*10));
            Dust(p,v,w,hue,pulse,seed);
            if(i%5==0)Point(p,.15f,hue,.38f*pulse,LightKind.Radiance);
            // A few non-uniform pairs scatter away from a shared origin.
            if(i%6==2)
            {
                var offset=Vector3.Cross(Vector3.UnitY,v)*(.13f*u)+sky*(.048f+.037f*u);
                Dust(p+offset*size,v,.82f*w,Pearl,pulse*.79f,seed+41);
            }
        }
    }

    private void Corona(ReadOnlySpan<Vector3> path,ReadOnlySpan<Vector3> floor,float age,float gain)
    {
        // Floating satellites are short separate bursts. Most of the light
        // lives in the air. Only a few short-lived faults touch the floor.
        for(int i=0;i<11;i++)
        {
            float q=age*(2.41f+i*.153f)+Random(i+237);
            float u=Fract(q);
            int seed=(int)q+i*379;
            float strength=Pow(Max(0,Sin(PI*u)),1.6f)*gain;
            int j=(int)(Random(seed+5)*29)+1;
            var p=path[j];
            var lateral=UnitOr(Vector3.Cross(Vector3.UnitY,path[j]-path[j+5]),right);
            float reach=(.23f+Random(seed+7)*.33f)*(Random(seed+61)>.5f?1:-1);
            float lift=i%3==0?.18f+Random(seed+1)*.35f:.62f*(Random(seed+1)-.56f);
            var target=p+size*(lateral*reach+Vector3.UnitY*lift);
            if(i%3==2)
            {
                float w=.25f+.43f*Random(seed+9);
                Cloud(Branch+Math.Min(3,(int)(u*4)),target,w,w,Random(seed+181)*Tau,Green,strength*.72f);
            }
            else
            {
                var shift=(path[j+4]-p)*.55f;
                ThreadAlong(i%3==0?Ring:Thin,p-shift,target+shift,(i%2==0?-.33f:.48f),
                    i%4==0?Pearl:Green,strength*.76f);
            }
            if(i%2==0)Point(target,.18f,Green,.30f*strength,LightKind.Radiance);
            Dust(target,path[j+1]-p,.032f,Pearl,strength,seed);
        }
        for(int i=0;i<3;i++)
        {
            float q=age*2.711f+i*.354f;
            int seed=(int)q+128*i;
            float v=Pow(Max(0,Sin(Fract(q)*PI)),4f)*gain;
            int j=(int)(Random(seed+22)*16);
            Vector3 cross=UnitOr(Vector3.Cross(Vector3.UnitY,floor[j]-floor[j+5]),right);
            Vector3 foot=floor[j]+cross*(size*(Random(seed+7)-.5f)*.63f);
            if(i!=1)ThreadAlong(Thin,path[j],foot,.38f,Green,.54f*v);
            var along=UnitOr(floor[j+5]-floor[j],forward);
            Stamp(LightKind.Filament,Sheet,foot,(cross*.75f+along*.32f)*size,
                (along*.26f-cross*.10f)*size,Green,.80f*v,Ring);
            Stamp(LightKind.Halo,Sheet,foot,cross*(size*.62f),along*(size*.37f),Green,.46f*v);
        }
    }
}
