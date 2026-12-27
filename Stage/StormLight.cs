using System.Numerics;
using static Kinesis.MotionMath;
using static System.MathF;

namespace Kinesis;

// All geometry is evaluated in world space on the local renderer. A sample
// of the actual travelled path is used for the wake, including changes of
// direction and height. GPose can run the same effect on a stationary copy.
internal sealed partial class StormLight(ZhuangArchive source)
{
    internal const int Capacity=448;
    internal const int Sheet=10;
    private readonly Vector3[] trail=new Vector3[160];
    private readonly Vector3[] rails=new Vector3[160];
    private readonly float[] stamp=new float[160];
    private int lastSerial,count,head,fill;
    private ThunderBody departure;
    private bool cameraCopy,electric;
    private float size,t;
    private Vector3 eye,across,up,at,forward,right;
    private DrawPart[] items=null!;
    private static readonly Vector3 Green=new(.055f,1,.709f),Pearl=new(.85f,1,.965f),
        Blue=new(.21f,.89f,.98f),Scarlet=new(1,.105f,.24f),Gold=new(1,.84f,.52f);
    private static float Random(int seed)
    {
        uint h=unchecked((uint)seed*747796405u+2891336453u);
        uint z=unchecked(((h>>((int)(h>>28)+4))^h)*277803737u);
        return ((z>>22)^z)/4294967296f;
    }
    private static float Fract(float a)=>a-Floor(a);
    private static float Noise(float a)=>float.Lerp(Random((int)Floor(a)),Random((int)Floor(a)+1),Ease(Fract(a)));
    private static Vector3 UnitOr(Vector3 v,Vector3 fallback)=>v.LengthSquared()>.00000001f?Vector3.Normalize(v):fallback;
    private void Stamp(LightKind kind,int tex,Vector3 p,Vector3 x,Vector3 y,Vector3 tint,float opacity,float phase=0)
    {
        if(!(opacity>.002f) || x.LengthSquared()<1e-11f || y.LengthSquared()<1e-11f)return;
        var m=new Matrix4x4(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,eye.X,eye.Y,eye.Z,0,p.X,p.Y,p.Z,1);
        items[count++]=new(-1,electric && kind!=LightKind.Bolt?Sheet:tex,m,new(tint,Min(1,opacity)),kind,phase);
    }
    private void Point(Vector3 p,float width,Vector3 tint,float opacity,LightKind kind=LightKind.Halo)=>
        Stamp(kind,7,p,across*(width*size),up*(width*size),tint,opacity);
    private void Stroke(Vector3 a,Vector3 b,float width,float opacity,Vector3 tint,float edge=0)
    {
        var x=b-a;
        if(x.LengthSquared()<.0000001f)return;
        var y=UnitOr(Vector3.Cross(eye,x),up);
        // Extend by a fixed fraction of the physical width for a round
        // falloff at both joints. Keep the CPU bounds and GPU quad identical.
        var span=electric?x+Vector3.Normalize(x)*(.84f*size*width):x*1.18f;
        Stamp(electric?LightKind.Electric:LightKind.Arc,7,(a+b)*.5f,span,y*(size*width),tint,opacity,edge);
    }
    private void Remember(in StagePose pose)
    {
        var a=pose.Time.Aerial;
        if(lastSerial!=a.Serial || cameraCopy!=pose.Photo || fill>0 &&
           (t<stamp[head] || t-stamp[head]>.16f || Vector3.DistanceSquared(trail[head],at)>4))
        {
            fill=0;lastSerial=a.Serial;cameraCopy=pose.Photo;departure=default;
        }
        // The host may continue committing poses after Alpha reaches zero,
        // or cull all callbacks. Keep the departure contour in both cases.
        if(a.Exiting || t>.39f)departure=default;
        else if(t<=ThunderClock.Vanish && pose.Body.Valid)departure=pose.Body;
        if(fill>0 && t-stamp[head]<.0035f)return;
        head=(head+1)%trail.Length;
        trail[head]=at;rails[head]=right;stamp[head]=t;fill=Math.Min(fill+1,trail.Length);
    }
    private Vector3 Previous(float elapsed,ref int cursor,out Vector3 lateral)
    {
        lateral=right;
        if(cameraCopy || fill<2)return at-forward*(elapsed*7.42f);
        float seek=t-elapsed;
        while(cursor+1<fill && stamp[(head+trail.Length-cursor-1)%trail.Length]>seek)cursor++;
        int j=(head+trail.Length-cursor)%trail.Length;
        if(cursor+1>=fill)
        {
            lateral=rails[j];
            return trail[j]-new Vector3(-lateral.Z,0,lateral.X)*(7.42f*(stamp[j]-seek));
        }
        int i=(j+trail.Length-1)%trail.Length;
        float blend=Unit((seek-stamp[i])/Max(.00001f,stamp[j]-stamp[i]));
        // An old spark keeps its own side of the path through a hairpin.
        lateral=Vector3.Lerp(rails[i],rails[j],blend);
        return Vector3.Lerp(trail[i],trail[j],blend);
    }
    private void Wake(in AerialFrame a,float strength)
    {
        float age=a.Exiting?t-a.Release:t;
        float release=Max(0,a.Release);
        float amplitude=Ease((t-.036f)/.084f)*(1-Ease((release-.004f)/.18f));
        if(amplitude<=.002f)return;
        float sign=a.Side==Side.Left?-1:1;
        float grow=Math.Clamp((age-.063f)/.178f,.08f,1)*(.895f+.104f*Cos(age*10.46f));
        float live=(.292f+.033f*Cos(t*4.2f))*grow;
        float u0=-age*2.24f+.067f*Sin(age*6.73f)+.098f*Sin(age*4.51f)+.065f*Sin(age*11.45f)+.581f;
        float h=source.Height[Math.Min(13,(int)(age*60))].X;
        if(age<.27f)
        {
            // Use the lateral sweep from the source solely for the arc,
            // including its excursion outside the visible skeletal range.
            var path=sign<0?source.Left:source.Right;
            float sample=Min(16,age*60);
            float weight=amplitude*(1-Ease((age-.201f)/.072f));
            var p=at+Vector3.UnitY*(h*size);
            for(int i=0;i<8;i++)
            {
                float f=Max(0,sample-i*.76f);
                var v=Vector3.Lerp(path[(int)f],path[(int)f+1],Fract(f));
                var q=at+(right*(v.X*.67f)+Vector3.UnitY*(v.Y+.114f)-forward*(.074f*i))*size;
                ThreadAlong(i%2==0?Ring:Thread,p,q,.21f,Green,.92f*weight*(1-i*.084f));p=q;
            }
        }
        float launch=Ease((age-.11f)/.135f);
        Span<Vector3> points=stackalloc Vector3[41];
        Span<Vector3> floor=stackalloc Vector3[41];
        Span<float> rim=stackalloc float[41];
        int cursor=0;
        for(int i=0;i<=40;i++)
        {
            float f=i*.025f,delay=f*live,z0=age-delay,b=Fract(u0+f*.93f*grow);
            float j=b*source.Spine.Length;
            int k=(int)j%128;
            var v=Vector4.Lerp(source.Spine[k],source.Spine[(k+1)%128],Fract(j));
            float ridge=(.72f+Noise(4.71f*z0+.34f)*.47f)*v.X;
            float x=sign*(.236f*Sin(6.17f*z0)+.152f*Sin(12.8f*z0+.8f)+.052f*Sin(5.1f*z0-1.11f))+ridge*1.67f;
            float y=h-.039f+.101f*Sin(6.73f*z0+1.12f)-ridge*1.17f+.105f*(Noise(11.8f*z0)-.5f);
            y+=.14f*source.Branch[(int)(Fract(b+.15f)*96)].X;
            float q=Ease(release/.156f);
            var centre=Previous(delay+release,ref cursor,out var lateral);
            var p=centre+lateral*((x*launch+sign*.18f*q)*size);
            points[i]=p+Vector3.UnitY*(Max(.32f,y+q*(.29f-f*.24f))*size);
            floor[i]=p+Vector3.UnitY*(.027f*size);
            rim[i]=Unit(v.Z*1.19f)*Ease((Noise(5.91f*age+913-f*4.31f)-.28f)/.42f);
        }
        // Soft light follows the measured arc, not a screen-space blur.
        // Each sample is still tested against world depth. Space the
        // halos by path distance and taper them before the last spark.
        for(int i=0;i<38;i+=2)
        {
            float f=i*.025f;
            float fall=1-Ease((f-.21f)/.77f);
            float pulse=.85f+.30f*Noise(t*7.17f-i*.16f);
            float rad=(.89f-.4f*f)*pulse;
            var p=points[i];
            Point(p,rad,Green,amplitude*fall*strength*pulse*.154f,LightKind.Radiance);
            if(i%6==0)
                Stamp(LightKind.Radiance,7,floor[i],right*(size*.82f),forward*(size*1.12f),
                    Green,amplitude*fall*strength*.119f);
        }
        // A tapered core follows the sampled source spine. Break its edges
        // with the authored filaments instead of drawing stick branches.
        for(int i=0;i<40;i++)
        {
            float f=i*.025f;
            float life=1-Ease((f-.34f)/.66f);
            float pulse=.56f+.46f*Noise(10*age-i*.17f);
            float edge=Noise(7*age+1.27f-i*.25f);
            float width=(.149f+.042f*Sin(i*.39f+t*11))*(.29f+.71f*life)*(1-.26f*f);
            float strengthHere=amplitude*life*pulse*strength;
            // Thin, broken inner red fringe. The leading pulse is white.
            Stroke(points[i],points[i+1],width,strengthHere*(.77f+.25f*edge),Pearl,rim[i]);
            if(i%7==1)Point(points[i],.25f,Green,strengthHere*.35f);
        }
        for(int i=0;i<8;i++)
        {
            float q=age*(1.28f+.17f*(i%3))+i*.37f;
            float u=Fract(q);
            int j=(int)(u*22),k=j+12+i%6;
            float blink=Sin(PI*u)*amplitude;
            float side=i%2==0?-1:1;
            float lift=.07f*Sin(i*2+age*4);
            var move=Vector3.UnitY*(size*lift);
            var lo=points[j]-move;
            var hi=points[k]+move;
            ThreadAlong(i%4==0?Hair:i%3==0?Ring:Thin,lo,hi,side*(.35f+.21f*Random(i)),
                i==7?Scarlet:Green,.64f*blink);
            if(i<3)ThreadAlong(Slice+((int)q&3),lo,hi,side*.124f,Pearl,.43f*blink);
        }
        Stamp(LightKind.Halo,Sheet,floor[0],right*(.92f*size),forward*(1.25f*size),Green,.26f*amplitude);
        Point(points[0],1.12f,Green,amplitude*strength*.23f,LightKind.Radiance);
        Point(points[0],.65f,Green,amplitude*strength*.45f);
        Point(points[0],.147f,Pearl,amplitude*strength);
        float spray=amplitude*Ease((age-.067f)/.118f);
        if(spray>.002f)
        {
            Corona(points,floor,age,spray);
            Drift(a,spray,h,sign);
            // The original dual-colour surface rides short pieces of the
            // wake. Do not span the corner with one straight billboard.
            for(int i=0;i<3;i++)
            {
                float shift=Fract(age*1.32f+i/3f);
                int j=(int)(shift*24);
                var x=points[j+9]-points[j];
                if(x.LengthSquared()<.019f*size*size)continue;
                var y=Vector3.Cross(eye,x);
                if(y.LengthSquared()<.18f*x.LengthSquared())continue;
                Stamp(LightKind.Bolt,7,(points[j]+points[j+9])*.5f,x,Vector3.Normalize(y)*(size*(i==2?-.24f:.21f)),
                    Pearl,spray*.52f*Sin(shift*PI),shift);
            }
        }
    }
    private void Flash(in AerialFrame a,in StagePose pose)
    {
        float f=a.Exiting?a.Release*60:a.Age*60;
        float start=a.Exiting?1-Ease((f-11)/24):1-Ease((f-4)/8);
        if(f>=(a.Exiting?35:24))return;
        float flash=a.Exiting?1-Ease(f/7):Ease(f/4)*(1-Ease((f-6)/5));
        var loc=source.Landing[Math.Min(61,(int)f+15)];
        var mid=at+size*(Vector3.UnitY*(a.Exiting?loc.X+.11f:.83f)+right*((a.Side==Side.Left?1:-1)*(a.Exiting?loc.Y:0)));
        var captured=pose.Body.Valid?pose.Body:departure;
        var body=captured.Valid?captured.Transform(pose.Root):default;
        float peak=Envelope(a);
        if(body.Valid)
        {
            float fit=a.Exiting?1-Ease((a.Release-.17f)/.16f):1;
            mid=Vector3.Lerp(mid,Vector3.Lerp(body.Hip,body.Neck,.33f),fit);
        }
        // The flash sits behind the rim. Keep the face legible and let
        // the hands and boots carry the last of the current.
        var surface=mid+eye*(.155f*size);
        Point(surface,2.49f,Green,.26f*flash,LightKind.Radiance);
        Point(surface,1.67f,Green,.40f*flash);
        Point(surface,.86f,Pearl,.44f*flash);
        for(int j=0;j<4 && start>.002f;j++)
        {
            var m=Matrix4x4.CreateScale(size*(.32f+.21f*flash))*Matrix4x4.CreateRotationY(j*.26f+t*2.3f)*
                Matrix4x4.CreateTranslation(mid);
            items[count++]=new(3+j,7,m,new(Green,.50f*start),LightKind.Stream,f*.016f+j);
        }
        for(int j=0;j<2 && start>.002f;j++)
        {
            var m=Matrix4x4.CreateScale(size*(.22f+.14f*flash))*Matrix4x4.CreateRotationZ(j*1.55f-.7f+f*.06f)*
                  Matrix4x4.CreateFromQuaternion(Quaternion.CreateFromRotationMatrix(
                  new(across.X,across.Y,across.Z,0,up.X,up.Y,up.Z,0,eye.X,eye.Y,eye.Z,0,0,0,0,1)))*
                  Matrix4x4.CreateTranslation(surface);
            items[count++]=new(7+j,8,m,new(Pearl,.69f*start),LightKind.Stream,j+.5f);
        }
        Dissolve(a,body,mid,peak);
        if(a.Exiting && f>17)
        {
            float land=Ease((f-17)/6)*(1-Ease((f-24)/11));
            var p=at+Vector3.UnitY*(.032f*size);
            var m=Matrix4x4.CreateScale(size*(.19f+.04f*(f-17)))*Matrix4x4.CreateRotationX(PI*.5f)*Matrix4x4.CreateTranslation(p);
            items[count++]=new(9,9,m,new(Green,land*.63f),LightKind.Stream,f/60);
            Contact(p,a.Side,land,Unit((f-17)/18));
        }
    }
    private void Performance(in StagePose pose)
    {
        float f=pose.Time.Frame;
        for(int i=0;i<source.Widgets.Length;i++)
        {
            var rig=source.Widgets[i];var key=rig.At(f);
            if(key.Alpha<=.003f)continue;
            var shift=Scene.Grip(key.Anchor,key.Left,key.Right,pose.Left,pose.Right);
            if(i==1)shift=Vector3.Lerp(shift,pose.Left-key.Left,.67f);
            if(i==2)shift=default;
            float limit=shift.Length();
            if(!float.IsFinite(limit))shift=default;
            else if(limit>.095f)shift*=.095f/limit;
            var root=Matrix4x4.CreateTranslation(shift)*pose.Root;
            var p=Vector3.Transform(key.Anchor,root);
            var light=i switch {0=>LightKind.Jade,1=>LightKind.Familiar,_=>LightKind.Silk};
            items[count++]=new(i,i,root,new(Vector3.One,key.Alpha),light,rig.Cursor(f));
            if(i==0)
            {
                Projection(p,f-540,key.Alpha,Vector3.Transform(pose.Right,pose.Root));
            }
            else if(i==1)
            {
                Point(p,.39f,Gold,.24f*key.Alpha);
                for(int j=0;j<14;j++)
                {
                    float u=Fract(f*.013f+Random(j+31)),q=Random(j+46)*2*PI;
                    var v=right*Cos(q)+forward*Sin(q);
                    Point(p+size*(v*(.08f+.28f*u)+Vector3.UnitY*(.55f*u-.18f)),.038f,Golden(j),Sin(PI*u)*key.Alpha*.81f,LightKind.Flare);
                }
            }
        }
        static Vector3 Golden(int j)=>j%3==0?Gold:Green;
    }
    internal int Draw(DrawPart[] parts,in StagePose pose,Quaternion camera)
    {
        count=0;items=parts;
        var a=pose.Time.Aerial;
        electric=a.IsThunder && a.Active;
        t=a.Age;
        size=new Vector3(pose.Root.M11,pose.Root.M12,pose.Root.M13).Length();
        if(!(size is >.02f and <6))return 0;
        at=pose.Root.Translation;eye=Vector3.Transform(Vector3.UnitZ,camera);
        across=Vector3.Transform(Vector3.UnitX,camera);up=Vector3.Transform(Vector3.UnitY,camera);
        if(pose.Time.Loop)
        {
            forward=UnitOr(Vector3.TransformNormal(Vector3.UnitZ,pose.Root),Vector3.UnitZ);
            right=UnitOr(Vector3.TransformNormal(Vector3.UnitX,pose.Root),Vector3.UnitX);
            Performance(pose);return count;
        }
        if(!a.IsThunder || !a.Active || a.Opacity<=.002f)return 0;
        forward=Vector3.Transform(Vector3.UnitZ,Yaw(a.Heading));
        right=new(forward.Z,0,-forward.X);
        Remember(pose);
        float beat=t%9.6f,pulse=0;
        foreach(var p in source.Beats)
        {
            float delta=(beat-p.X-.004f)/.058f;
            if(Abs(delta)<3)pulse+=p.Y*Exp(-delta*delta);
        }
        Wake(a,.77f+.31f*pulse+.17f*Noise(t*10+5));
        Flash(a,pose);
        return count;
    }
}
