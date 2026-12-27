using System.Numerics;
using static Kinesis.MotionMath;
using static System.MathF;

namespace Kinesis;

internal sealed partial class StormLight
{
    // The authored edge-light samples occupy two disjoint parts of the
    // source timeline. Never run this on the 9.6 s repeating wake clock.
    private float Envelope(in AerialFrame a)
    {
        float cursor=a.Exiting?48+a.Release*60:Min(47,41+a.Age*60);
        if(cursor>=source.Rim.Length-1)return 0;
        int k=(int)cursor;
        float rim=float.Lerp(source.Rim[k],source.Rim[k+1],cursor-k);
        return Unit(rim)*(a.Exiting?1:1-Ease((a.Age-ThunderClock.Vanish)/.085f));
    }

    // Project at the joints. Offsetting towards the camera used to move
    // the pulse off the wrists and boots in close, wide-angle shots.
    private void Sheath(Vector3 a,Vector3 b,float width,float energy,float phase)
    {
        Vector3 edge=b-a;
        float along=Vector3.Dot(edge,eye);
        Vector3 flat=edge-eye*along;
        Vector3 axis=UnitOr(flat,up);
        var span=width*size;
        Vector3 normal=UnitOr(Vector3.Cross(eye,axis),across);
        // Padding the quad at the ends compresses its depth gradient.
        // Allow the shader to recover both ends of foreshortened limbs.
        float pad=.5f*Abs(along)/Max(.001f,flat.Length()+span);
        // Veil RGB carries ground height, scale and axial padding. The
        // shader supplies the actual colour and checks the visible surface.
        Stamp(LightKind.Veil,7,(a+b)*.5f,edge+axis*span,normal*span,
            new(at.Y,size,pad),energy,phase);
    }

    private void Dissolve(in AerialFrame a,in ThunderBody body,Vector3 centre,float rim)
    {
        bool restore=a.Exiting;
        float elapsed=restore?a.Release:a.Age;
        float wave=restore?elapsed/.32f:elapsed/.18f;
        float spin=a.Side==Side.Left?1:-1;
        float surge=restore?1-Ease((elapsed-.055f)/.31f):Ease(elapsed/.055f)*(1-Ease((elapsed-.105f)/.088f));
        if(body.Valid && rim>.008f)
        {
            // Leave sparks behind early, but keep the illuminated skin on
            // the moving pose up to the last visible launch sample.
            float gone=restore?0:Max(0,elapsed-ThunderClock.Vanish);
            int cursor=0;
            Vector3 lag=gone>0?Previous(gone,ref cursor,out _)-at:default;
            float sparkAge=restore?0:Max(0,elapsed-.073f);
            cursor=0;
            Vector3 drift=sparkAge>0?Previous(sparkAge,ref cursor,out _)-at-lag:default;
            float phase=(restore?1:-1)*elapsed;
            // Local sheath only. The original burst and trailing sparks
            // keep their authored timing during the reveal.
            if(!restore)rim=Max(rim,Ease(elapsed/.022f)*(1-Ease((elapsed-.083f)/.085f)));
            var hip=body.Hip+lag;
            var neck=body.Neck+lag;
            var head=body.Head+lag;
            Sheath(hip,neck,.65f,.81f*rim,phase);
            Sheath(neck,head+UnitOr(head-neck,up)*(size*.098f),.46f,.65f*rim,phase);
            Sheath(body.LeftShoulder+lag,body.RightShoulder+lag,.45f,.53f*rim,phase);
            for(int j=0;j<2;j++)
            {
                bool left=j==0;
                var shoulder=(left?body.LeftShoulder:body.RightShoulder)+lag;
                var elbow=(left?body.LeftElbow:body.RightElbow)+lag;
                var hand=(left?body.LeftHand:body.RightHand)+lag;
                var knee=(left?body.LeftKnee:body.RightKnee)+lag;
                var foot=(left?body.LeftFoot:body.RightFoot)+lag;
                Sheath(shoulder,elbow,.34f,rim,phase);
                Sheath(elbow,Vector3.Lerp(elbow,hand,1.24f),.28f,rim,phase);
                Sheath(hip,knee,.38f,.93f*rim,phase);
                Sheath(knee,foot,.40f,rim,phase);
                // Current travels to the extremities on exit and converges
                // on the torso at launch. Avoid straight skeletal lines.
                for(int h=0;h<2;h++)
                {
                    float sign=left?1:-1;
                    float seed=j*.33f+h*.19f;
                    var origin=h==0?hand:foot;
                    var joint=h==0?elbow:knee;
                    var curl=across*(.16f*sign)+up*(.055f+.04f*Sin(wave*8+seed*19));
                    var end=Vector3.Lerp(joint,h==0?neck:hip,.33f)+size*curl;
                    origin+=drift+eye*(.082f*size);
                    end+=drift+eye*(.11f*size);
                    var arc=restore?origin:end;
                    var target=restore?end:origin;
                    float e=surge*(.71f+.22f*Noise(t*12+seed*31));
                    ThreadAlong(Thread,arc,target,.185f,Green,e);
                    ThreadAlong(Thin,arc,target,-.29f,Pearl,e*.78f);
                    Point(origin,.32f,Green,.60f*e,LightKind.Radiance);
                    Point(origin,.09f,Pearl,e);
                }
            }
        }
        Scatter(centre,a,body,elapsed);
        if(surge<.007f)return;
        float clock=Unit(wave);
        float veil=restore?Pow(Max(0,Sin(clock*PI)),.70f):surge;
        // There is no baked character cutout. This backlight is behind
        // the actor and can be interrupted by their real depth silhouette.
        var rear=centre-eye*(size*.14f);
        float cloud=restore?1.07f+.85f*clock:1.79f-.67f*clock;
        for(int j=0;j<5;j++)
        {
            float phase=Random(j+321)*Tau;
            float angle=phase+spin*clock;
            var ray=right*Cos(phase)+forward*Sin(phase);
            var p=rear+size*(ray*(.21f+.30f*clock)+Vector3.UnitY*(.24f*Sin(phase*4)+clock*.19f));
            float power=surge*(.59f+.33f*Random(j+817));
            Cloud(Vapour+(j&3),p,cloud,cloud*.85f,angle,Green,.25f*power);
            Cloud(Branch+((j+Math.Min(3,(int)(clock*4)))&3),p,.82f+clock*.36f,.86f+clock*.35f,angle,
                j==2?Pearl:Green,.82f*power);
            var dir=across*Cos(angle)+up*Sin(angle);
            var normal=up*Cos(angle)-across*Sin(angle);
            Stamp(LightKind.Fracture,Sheet,p,dir*(size*cloud),normal*(size*cloud*.85f),
                j%2==1?Green:Blue,power*.49f,elapsed+phase);
        }
        // Surface streaks have their own phase and a soft texture at
        // either end. The openings rotate around the actor on two levels.
        for(int j=0;j<9;j++)
        {
            float theta=spin*(j*2.39996f+clock*1.78f);
            Vector3 outwards=right*Cos(theta)+forward*Sin(theta);
            var tangent=forward*Cos(theta)-right*Sin(theta);
            float radius=restore?.29f+.49f*clock:.54f-.29f*clock;
            var point=centre+size*(outwards*(radius*(.6f+.43f*Random(j+8)))+
                Vector3.UnitY*((Random(j+93)-.49f)*1.45f+.23f*(clock-.5f)));
            var half=size*(tangent*(.32f+.24f*Random(j+18))+
                Vector3.UnitY*(.37f*Sin(theta+clock*2)));
            float flicker=veil*(.67f+.3f*Noise(elapsed*13+j*64));
            ThreadAlong(j%3==0?Ring:Thin,point-half,point+half,(j%2==0?-.52f:.41f),
                j%4==1?Pearl:Green,flicker);
            if(j%2==0)ThreadAlong(Slice+(j%4),point-half,point+half,.137f,
                j==4?Scarlet:Green,flicker*.54f);
        }
    }
    private void Scatter(Vector3 origin,in AerialFrame a,in ThunderBody body,float elapsed)
    {
        // Long detached fragments are deliberately separate from the
        // brief 0.1 s flash. Entry and exit share neither seed nor clock.
        bool restore=a.Exiting;
        for(int i=0;i<87;i++)
        {
            int seed=(restore?519:237)+i*101;
            float delay=.012f+.085f*Random(seed);
            float life=restore?.145f+.243f*Random(seed+1):.135f+.155f*Random(seed+1);
            float since=elapsed-delay,u=since/life;
            if(u<=0||u>=1)continue;
            float p=1-(1-u)*(1-u);
            float phi=Random(seed+2)*Tau;
            int cursor=0;
            var born=Previous(since,ref cursor,out var lateral);
            var ray=lateral*Cos(phi)+new Vector3(-lateral.Z,0,lateral.X)*Sin(phi);
            float height=Random(seed+3)*1.26f-.59f;
            float z=Random(seed+4)-.4f;
            float spread=.36f+Random(seed+5)*.68f;
            var anchor=origin;
            if(body.Valid && i%3==0)
                anchor=(i%4) switch {0=>body.LeftFoot,1=>body.RightFoot,2=>body.LeftHand,_=>body.RightHand};
            else anchor+=Vector3.UnitY*(height*size);
            float dist=.12f+p*spread;
            var velocity=ray*spread+Vector3.UnitY*(z-.62f*u);
            var centre=anchor+(born-at)*.78f+size*(ray*dist+Vector3.UnitY*(p*z-.30f*u*u));
            centre.Y=Max(centre.Y,born.Y+.024f*size);
            float power=Ease(u*6)*(1-Ease((u-.43f)/.57f));
            float w=.013f+Random(seed+6)*.042f;
            var hue=i%13==8?Scarlet:i%3==0?Pearl:Green;
            Dust(centre,velocity,w*(1-.24f*u),hue,power,seed);
            if(i%5==0)Point(centre,.26f,hue,.39f*power,LightKind.Radiance);
        }
    }
    private void Contact(Vector3 p,Side side,float land,float u)
    {
        p+=right*size*(side==Side.Left?-.085f:.085f);
        float r=.18f+.7f*Ease(u);
        Stamp(LightKind.Halo,Sheet,p,right*size*(.88f+u),forward*size*1.56f,Green,.46f*land);
        Point(p,.73f,Green,land*.42f,LightKind.Radiance);
        Point(p,.31f,Pearl,land*.50f);
        for(int i=0;i<7;i++)
        {
            float angle=i*2.39996f;
            var ray=forward*Sin(angle)+right*Cos(angle);
            var tangent=Vector3.Cross(ray,Vector3.UnitY);
            var dest=p+ray*(size*(r*(.48f+.28f*Random(i+198))));
            Stamp(LightKind.Filament,Sheet,dest,tangent*(size*.71f),ray*(size*.31f),
                i%2==0?Pearl:Green,land*.95f,Ring);
            ThreadAlong(Thin,p,dest+Vector3.UnitY*(.14f*size),.31f,Green,land*.78f);
            Cloud(Vapour+(i&3),dest+Vector3.UnitY*(.053f*size),.58f,.18f,.18f*Sin(angle),Green,land*.21f);
        }
        for(int i=0;i<43;i++)
        {
            int seed=41+i*491;
            float v=(u-.25f*Random(seed))/(.41f+.34f*Random(seed+1));
            if(v<=0||v>=1)continue;
            float theta=Tau*Random(seed+2);
            var ray=forward*Sin(theta)+right*Cos(theta);
            float height=.05f+.44f*Random(seed+3);
            var foot=p+size*(ray*(.08f+(.25f+Random(seed+4)*.63f)*v)+Vector3.UnitY*(height*4*v*(1-v)));
            Dust(foot,ray+Vector3.UnitY*(1-2*v),.009f+.024f*Random(seed+6),
                i%3==1?Pearl:Green,Sin(PI*v)*land,seed);
        }
    }
}
