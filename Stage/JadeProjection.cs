using System.Numerics;
using static Kinesis.MotionMath;
using static System.MathF;

namespace Kinesis;

// The projection, its lanterns and detached gate all run on the performing
// actor's clock. The camera only affects the little luminous points.
internal sealed partial class StormLight
{
    private static readonly Vector3 Frost=new(.53f,.95f,1),Amber=new(1,.65f,.31f);
    private void Projection(Vector3 emitter,float frame,float alpha,Vector3 hand)
    {
        Point(emitter,.284f,new(.27f,1,.43f),.72f*alpha);
        Point(emitter,.106f,Pearl,.89f*alpha);
        float rise=Ease((frame-185)/47);
        float on=alpha*rise*(1-Ease((frame-1040)/48));
        if(on<=.002f)return;
        float width=size*(.44f+.56f*rise);
        var y=Vector3.UnitY*size;
        var centre=emitter+y*(.205f+.007f*Cos(frame*.046f));
        var floor=centre-forward*(.016f*size);
        for(int k=0;k<3;k++)
        {
            float a=k*PI/3;
            Stamp(LightKind.Projector,6,(emitter+centre)*.5f,(right*Cos(a)+forward*Sin(a))*(width*.975f),
                centre-emitter,Green,on*(k==0?.51f:.36f),frame*.04f);
        }
        Stamp(LightKind.Glyph,3,floor,right*(width*.98f),forward*(width*.98f),Green,on*.95f);
        Stamp(LightKind.Glyph,4,floor+y*.018f,right*(width*.62f),forward*(width*.62f),Pearl,on*.86f,-frame*.002f);
        Stamp(LightKind.Seal,5,floor+y*.027f,right*width*.41f,forward*width*.41f,Gold,on*.55f);
        Point(centre,.49f,Green,on*.33f);
        // A gently terraced wall. Leave the near-left opening empty until
        // the corresponding piece is returned by the raised hand.
        for(int j=0;j<32;j++)
        {
            if(j is 0 or 16 or 15 or 17 or 31 or 1)continue;
            float a=j*PI/16,c=Cos(a),s=Sin(a);
            var h=y*(.058f+.075f*Random(71+j)+.016f*Abs(c));
            var axis=(right*s-forward*c)*(.084f*width);
            var foot=floor+width*(.467f*right*c+.36f*forward*s)+y*(.013f*Sin(4*a)-.018f);
            float strength=on*(.51f+.32f*(1-s)*.5f);
            Stamp(LightKind.Facade,7,foot+h*.5f,axis,h,Frost,strength,j);
            if(j%3==0)Point(foot+h,.039f,Gold,on*.89f,LightKind.Flare);
        }
        for(int j=0;j<23;j++)
        {
            float a=2.4f*j,r=.07f+.204f*Random(j+81);
            var foot=floor+width*r*(right*Cos(a)+forward*Sin(a));
            var h=y*(.023f+Random(j+11)*.088f);
            var wall=(right*Cos(a)+forward*Sin(a))*(width*(.037f+.074f*Random(119+j)));
            Stamp(LightKind.Facade,7,foot+h*.5f,wall,h,j%5==0?Gold:Green,on*.73f,j);
            if(j%2==0)Stamp(LightKind.Lantern,7,foot+h,wall,forward*width*.046f,Gold,on*.58f,j);
        }
        Tower(floor+right*(width*.022f)+y*.023f,.81f,.218f,on*rise);
        Tower(floor+right*(width*.472f)-y*.02f,1,.164f,on*rise);
        var gate=floor-right*(width*.471f)-y*.02f;
        float fitted=Ease((frame-747)/18);
        Tower(gate,1,.164f,on*fitted);
        Point(gate+y*.075f,.29f,Green,on*Ease((frame-735)/21)*(1-Ease((frame-756)/24)));
        Gate(centre,gate,frame,hand,on,1-fitted);
    }

    private void Tower(Vector3 foot,float scale,float height,float on)
    {
        if(on<.002f)return;
        var h=Vector3.UnitY*(size*height*on);
        var x=right*(size*scale*.099f);
        var z=forward*(size*scale*.094f);
        var roof=foot+h;
        Stamp(LightKind.Facade,7,foot+.5f*h,x,h,Frost,on*.92f,51);
        Stamp(LightKind.Facade,7,foot+.5f*h,z,h,Frost,on*.75f,55);
        for(int j=0;j<4;j++)
        {
            var basePoint=foot+(j%2==0?.35f:-.35f)*x+(j>1?.31f:-.31f)*z;
            Stroke(basePoint,basePoint+h*1.17f,.0079f,on*.62f,Gold);
        }
        for(int j=0;j<2;j++)
        {
            var p=roof-h*(j*.088f);
            var w=x*(1.32f-.25f*j);
            var d=z*(1.32f-.25f*j);
            Stamp(LightKind.Lantern,7,p,w,d,Amber,on*.93f);
            Stroke(p-w*.52f,p+w*.52f,.0095f,on*.74f,Gold);
            Stroke(p-d*.52f,p+d*.52f,.0095f,on*.74f,Gold);
        }
        Point(roof,.117f,Gold,on*.57f);
    }

    private void Gate(Vector3 centre,Vector3 target,float f,Vector3 hand,float on,float free)
    {
        var y=Vector3.UnitY*size;
        // The first fragment is suspended above the fingers, then the
        // main panels rise into view over the head and descend in an arc.
        float box=on*Ease((f-216)/29)*(1-Ease((f-478)/19));
        if(box>.002f)
        {
            var p=centre+size*(-.487f*right-.102f*forward)+y*(.559f+.012f*Sin(f*.058f));
            var reach=hand-p;
            if(reach.LengthSquared()<.075f*size*size)
                p+=reach*(.23f*Ease((f-410)/72));
            float a=f*.011f+.54f;
            var x=(right*Cos(a)+forward*Sin(a))*(size*.084f);
            var z=(forward*Cos(a)-right*Sin(a))*(size*.084f);
            for(int k=-1;k<2;k++)
            {
                var q=p+y*(k*.043f)+x*(.079f*Sin(k*2.08f));
                var side=x*(1-k*.14f);var h=y*.043f;
                Stamp(LightKind.Lantern,7,q+.5f*z,side,h,Frost,box*.83f,k);
                Stamp(LightKind.Lantern,7,q-.5f*z,side,h,Frost,box*.76f,k);
                Stamp(LightKind.Lantern,7,q+.5f*side,z,h,Pearl,box*.83f,k);
                Stamp(LightKind.Lantern,7,q-.5f*side,z,h,Pearl,box*.72f,k);
                Stamp(LightKind.Facade,7,q,x,y*.045f,Frost,box*.86f,k+1);
            }
            Point(p,.19f,Frost,box*.34f);
        }
        float panels=on*free*Ease((f-505)/26);
        if(panels<=.002f)return;
        var values=source.Gate;
        float sample=System.Math.Clamp((f-611)*.5f,0,70);
        int j=System.Math.Min((int)sample,69);
        float high=1-Ease((f-597)/66);
        for(int k=0;k<3;k++)
        {
            var a=Vector4.Lerp(values[j*3+k],values[(j+1)*3+k],sample-j);
            var p=target+right*(size*.94f*(.473f-a.X))+y*(.067f+.94f*(a.Y-1.045f)+.134f*high)+
                forward*(size*.84f*(a.Z-.61f));
            float angle=a.W+(k-1)*.84f;
            var w=right*Cos(angle)+forward*Sin(angle);
            Stamp(LightKind.Lantern,7,p,w*(size*.102f),y*.131f,Frost,panels*.88f,k);
            Stamp(LightKind.Facade,7,p,w*(size*.09f),y*.127f,Frost,panels*.44f,k);
            Point(p-y*.06f,.052f,Green,panels*.59f);
        }
    }
}
