using System.Numerics;
using System.Runtime.InteropServices;
using Kinesis;
using TerraFX.Interop.DirectX;
using static System.MathF;

internal static unsafe partial class Program
{
    // FK test fixture. These reference lengths are local to the test,
    // never used to position a particle on a live or scaled skeleton.
    private static ThunderBody ThunderFigure(MotionBank bank,Sample sample,Vector3[]? placed=null,
        Quaternion[]? oriented=null,float armScale=1)
    {
        var pos=placed??new Vector3[106];
        var rot=oriented??new Quaternion[106];
        var bones=new Dictionary<string,Vector3>();
        for(int j=0;j<bank.Joints.Length;j++)
        {
            var key=bank.Joints[j];
            int n=key.Index;
            float side=n is 5 or 34 or 47?1:-1;
            Vector3 offset=n switch
            {
                1=>sample.Local(1), 5 or 6=>new(.1053f,0,side*.08023f),
                11=>new(.12165f,0,0),18 or 19=>new(.35614f,0,0),22=>new(.11608f,0,0),
                29 or 30=>new(.06194f,0,0),33=>new(.11158f,0,0),
                34 or 35=>new(.02773f,-.00568f,side*.02372f),44 or 45=>new(.39385f,0,0),
                46=>new(.09721f,0,0),47 or 48=>new(.09401f,.02954f,side*.00561f),
                59 or 60=>new(.24921f,0,0),64 or 65=>new(.21117f,0,0),_=>default
            };
            if(n>65)continue;
            if(n is 59 or 60 or 64 or 65)offset*=armScale;
            int parent=Array.FindIndex(bank.Joints,x=>x.Name==key.Parent);
            int p=parent<0?0:bank.Joints[parent].Index;
            var q=p==0?Quaternion.Identity:rot[p];
            pos[n]=pos[p]+Vector3.Transform(offset,q);
            rot[n]=q*sample.Rotation(j);
            bones.Add(key.Name,pos[n]);
        }
        var body=ThunderBody.From(ThunderBody.Names.Select(n=>bones[n]).ToArray());
        Check(body.Valid && Vector3.Distance(body.LeftFoot,body.LeftKnee)>.30f &&
            Vector3.Distance(body.RightFoot,body.RightKnee)>.30f,"Thunder anchor bound above ankle");
        return body;
    }

    // Draw a depth-only proxy from the same 13 posed joints. Different
    // shoulder widths and arm shapes exercise soft clipping and sleeve rims.
    private static void Proxy(ThunderBody body,Action<Vector3,Vector3,float> span)
    {
        var p=body.Hip;var n=body.Neck;
        var top=Vector3.Normalize(body.Head-n);
        span(p,n,.120f);span(p,Vector3.Lerp(p,n,.27f),.139f);
        span(Vector3.Lerp(p,n,.60f),Vector3.Lerp(p,n,.82f),.148f);
        span(body.LeftShoulder,body.RightShoulder,.092f);
        span(n,body.Head,.065f);span(body.Head,body.Head+top*.069f,.113f);
        for(int side=0;side<2;side++)
        {
            bool l=side==0;
            var arm=l?body.LeftShoulder:body.RightShoulder;
            var elbow=l?body.LeftElbow:body.RightElbow;
            var hand=l?body.LeftHand:body.RightHand;
            var foot=l?body.LeftFoot:body.RightFoot;
            var knee=l?body.LeftKnee:body.RightKnee;
            span(arm,elbow,.058f);span(elbow,hand,.046f);
            span(hand,Vector3.Lerp(elbow,hand,1.38f),.038f);
            span(p,knee,.084f);span(knee,foot,.062f);
        }
    }

    private static float[] ProxyDepth(ThunderBody body,Matrix4x4 view,Matrix4x4 projection,int w,int h,
        bool block=false,byte[]? shade=null,float scale=1)
    {
        float[] depth=new float[w*h];
        Array.Fill(depth,1f);
        float focal=projection.M22*h*.5f;
        void Sphere(Vector3 joint,float radius)
        {
            radius*=scale;
            var p=Vector3.Transform(joint,view);
            float z=-p.Z,f=focal/z,r=radius*f,x0=w*.5f+p.X*f,y0=h*.5f-p.Y*f;
            for(int y=Math.Max(0,(int)(y0-r));y<Math.Min(h,(int)(y0+r+1));y++)
            for(int x=Math.Max(0,(int)(x0-r));x<Math.Min(w,(int)(x0+r+1));x++)
            {
                float a=(x+.5f-x0)/r,b=(y+.5f-y0)/r,d=1-a*a-b*b;
                if(d<=0)continue;
                float c=Sqrt(d),near=z-c*radius;
                float v=-projection.M33+projection.M43/near;
                int k=y*w+x;
                if(depth[k]<=v)continue;
                depth[k]=v;
                if(shade!=null)shade[k]=(byte)(34+46*Max(0,.31f*c-.55f*a-.75f*b)+64*Pow(1-c,2));
            }
        }
        Proxy(body,(a,b,r)=>{
            int steps=(int)Ceiling(Vector3.Distance(a,b)/(.29f*r));
            for(int k=0;k<=steps;k++)Sphere(Vector3.Lerp(a,b,(float)k/Math.Max(1,steps)),r);
        });
        if(block)for(int y=0;y<h;y++)Array.Fill(depth,0,y*w,w/2);
        return depth;
    }

    private static void TestDischarge(MotionBank bank,GpuScene gpu,bool aa)
    {
        const int w=640,h=400;
        var proj=Matrix4x4.CreatePerspectiveFieldOfView(.69f,(float)w/h,.1f,80);
        int count=0,high=0;
        foreach(var side in new[]{Side.Left,Side.Right})
        foreach(var time in new[]{(.067f,-1f),(.114f,-1f),(3.4f,.055f),(3.533f,.188f)})
        foreach(float yaw in new[]{-.46f,1.32f,2.65f})
        {
            bool back=time.Item2>=0;
            var air=ThunderClock.Sample(bank.Thunder!,11,side,time.Item1,time.Item2,0,back?ThunderMode.Stand:ThunderMode.Surge);
            var body=ThunderFigure(bank,air.Ride);
            var target=body.Hip+.10f*Vector3.UnitY;
            var view=Matrix4x4.CreateLookAt(target+new Vector3(Sin(yaw)*3,.64f,3*Cos(yaw)),target,Vector3.UnitY);
            var pose=new StagePose(new(Node.Stride,11,1,0,air),Matrix4x4.Identity,body.LeftHand,body.RightHand,1,
                Photo:true){Body=body};
            var real=ProxyDepth(body,view,proj,w,h,true);
            var depth=UploadDepth(real,w,h);
            try
            {
                byte[] Draw(StagePose shot)
                {
                    var bytes=new byte[w*h];
                    Check(gpu.Draw(context,depth,shot,view,proj,w,h)!=0 && gpu.LastDepth,"no depth pass");
                    Check(Pixels(gpu,"",bytes)>100,"empty half");
                    return bytes;
                }
                var open=Draw(pose);
                high=Math.Max(high,gpu.WindInstances);
                Check(gpu.WindBatches<=9,"unbounded thunder batches");
                Check(open.SequenceEqual(Draw(pose)),"paused thunder changed");
                var missing=pose with {Body=default};
                if(!back)Check(open.SequenceEqual(Draw(missing)),"lost last launch pose on cull");
                var restart=missing with {Time=new(Node.Stride,12,1,0,air with {Serial=12})};
                var baseOnly=Draw(restart);
                int changed=0,lit=0;
                for(int i=0;i<open.Length;i++)
                {
                    if(i%w<w/2)Check(open[i]==0,"light escaped wall");
                    else if(real[i]<1 && open[i]>baseOnly[i]+4)changed++;
                    if(real[i]<1 && open[i]>12)lit++;
                }
                Check(lit>8 && changed>2,$"no silhouette {side} {time} {yaw} {lit} {changed}");
                count++;
            }
            finally{depth->Release();}
        }
        Console.WriteLine($"OK thunder silhouette: {count} poses + culling, antialias={aa}, max sprites={high}.");
    }

    // Exercise the actual game-style reversed projection, world offsets,
    // model scaling and a horizontal floor within the launch volumes.
    private static void TestMantleDepth(MotionBank bank,GpuScene gpu,bool aa,ID3D11ShaderResourceView* clear)
    {
        const int w=448,h=280;
        int count=0;
        double worst=0,floorLeak=0,dim=1;
        foreach(bool back in new[]{false,true})
        foreach(float scale in new[]{.78f,1f,1.23f})
        foreach(float lift in new[]{.73f,3.85f})
        {
            var air=ThunderClock.Sample(bank.Thunder!,16,Side.Right,back?4.08f:.05f,back?.083f:-1,0,
                back?ThunderMode.Stand:ThunderMode.Surge);
            var body=ThunderFigure(bank,air.Ride);
            var root=Matrix4x4.CreateScale(scale)*Matrix4x4.CreateRotationY(.35f)*
                Matrix4x4.CreateTranslation(16,scale<1?-35:26,-62);
            var pose=new StagePose(new(Node.Stride,16,1,0,air),root,body.LeftHand,body.RightHand,1,
                Photo:true){Body=body};
            body=body.Transform(root);
            var target=body.Hip+.14f*scale*Vector3.UnitY;
            var eye=target+new Vector3(-2.81f,lift,1.30f)*scale;
            var view=Matrix4x4.CreateLookAt(eye,target,Vector3.UnitY);
            var proj=Matrix4x4.CreatePerspectiveFieldOfView(.69f,(float)w/h,.1f,90);
            var reverse=proj;
            reverse.M33=-1-proj.M33;reverse.M43=-proj.M43;
            Matrix4x4.Invert(view,out var camera);
            var mask=ProxyDepth(body,view,proj,w,h,scale:scale);
            var scene=new float[mask.Length];
            var empty=new byte[mask.Length*4];
            Check(gpu.Draw(context,clear,pose,view,proj,w,h)!=0,"empty light pass");
            Pixels(gpu,"",null,empty);
            for(int i=0;i<scene.Length;i++)
            {
                var ray=Vector3.TransformNormal(new Vector3((2*(i%w+.5f)/w-1)/proj.M11,
                    (1-2*(i/w+.5f)/h)/proj.M22,-1),camera);
                float ground=ray.Y<-.0001f?(root.Translation.Y-eye.Y)/ray.Y:100;
                float plane=Min(1,-proj.M33+proj.M43/ground);
                if(mask[i]>=plane)mask[i]=1;
                scene[i]=Min(mask[i],plane);
            }
            byte[] Draw(bool inverted)
            {
                var pixels=new byte[empty.Length];
                var depth=UploadDepth(inverted?Array.ConvertAll(scene,z=>1-z):scene,w,h);
                try
                {
                    Check(gpu.Draw(context,depth,pose,view,inverted?reverse:proj,w,h)!=0,"bad depth");
                    Pixels(gpu,"",null,pixels);
                }
                finally{depth->Release();}
                return pixels;
            }
            var regular=Draw(false);
            var flipped=Draw(true);
            double slope=0,total=0,leak=0;
            int area=0;
            for(int i=0;i<scene.Length;i++)
            {
                double baseLight=Light(regular,i),reversedLight=Light(flipped,i);
                slope+=Math.Abs(baseLight-reversedLight);
                if(mask[i]<1){total+=reversedLight;area++;}
                else leak+=Math.Max(0,reversedLight-Light(empty,i));
            }
            Check(area>200,"floor hid whole pose");
            dim=Math.Min(dim,total/area);
            worst=Math.Max(worst,slope/area);
            floorLeak=Math.Max(floorLeak,leak/area);
            count++;
        }
        Check(dim>.75 && worst<.012 && floorLeak<.005,
            $"mantle missed reversed depth or lit floor {dim} {worst} {floorLeak}");
        Console.WriteLine(FormattableString.Invariant($"OK thunder depth: {count} views, antialias={aa}, dimmest={dim:F4}, error={worst:F5}, floor={floorLeak:F5}."));
    }

    private static double Light(byte[] p,int i)
    {
        int j=4*i;
        return (.2126*p[j]+.7152*p[j+1]+.0722*p[j+2])*p[j+3]/65025;
    }

    // Measure resolved RGB * alpha on the posed character, independently of
    // the size of the background burst. A second draw simulates hair/cloth
    // that stopped writing depth while fading out. Neither uses scene colour.
    private static void TestMantle(MotionBank bank,GpuScene gpu,bool aa,ID3D11ShaderResourceView* clear)
    {
        const int w=640,h=400;
        var proj=Matrix4x4.CreatePerspectiveFieldOfView(.69f,(float)w/h,.1f,80);
        var rows=new List<string>{"aa\texit\tms\tside\tview\tdepth\tarea\tlight\tbright\toutside"};
        var pixels=new byte[w*h*4];
        foreach(bool exit in new[]{false,true})
        foreach(int ms in exit?new[]{0,33,83,150,220,330,400}:new[]{17,33,50,83,100,150,205})
        foreach(var side in new[]{Side.Left,Side.Right})
        {
            float t=ms*.001f;
            var air=ThunderClock.Sample(bank.Thunder!,15,side,exit?3.345f+t:t,exit?t:-1,0,
                exit?ThunderMode.Stand:ThunderMode.Surge);
            var body=ThunderFigure(bank,air.Ride);
            var pose=new StagePose(new(Node.Stride,15,1,0,air),Matrix4x4.Identity,body.LeftHand,body.RightHand,1,
                Photo:true){Body=body};
            var target=body.Hip+.1f*Vector3.UnitY;
            foreach(float yaw in new[]{-.46f,1.32f,2.65f})
            {
                var view=Matrix4x4.CreateLookAt(target+new Vector3(Sin(yaw)*3,.64f,3*Cos(yaw)),target,Vector3.UnitY);
                var mask=ProxyDepth(body,view,proj,w,h);
                var surface=UploadDepth(mask,w,h);
                try
                {
                    foreach(bool solid in new[]{true,false})
                    {
                        Check(gpu.Draw(context,solid?surface:clear,pose,view,proj,w,h)!=0,"no mantle pass");
                        Pixels(gpu,"",null,pixels);
                        int area=0,bright=0;
                        double light=0,off=0;
                        for(int i=0;i<mask.Length;i++)
                        {
                            double l=Light(pixels,i);
                            if(mask[i]>=1){off+=l;continue;}
                            light+=l;
                            area++;
                            if(l>.60)bright++;
                        }
                        Check(area>500,"missing surface mask");
                        light/=area;
                        off/=mask.Length-area;
                        double ratio=(double)bright/area;
                        // Gate surface exposure and spill independently: scaling
                        // up a screen-wide flash cannot satisfy this test.
                        if(exit?ms<=83:ms is 50 or 83 or 100)
                        {
                            Check(light>(solid?.78:.56) && (!solid || ratio>.85) && off<.13,
                                $"weak mantle or spill {exit} {ms} {side} {yaw} {solid} {light} {ratio} {off}");
                        }
                        if(exit && ms==150 && solid)Check(light>.50,"premature return fade");
                        if(exit && ms>=330)Check(light<.12,"lingering return light");
                        rows.Add(FormattableString.Invariant($"{(aa?1:0)}\t{(exit?1:0)}\t{ms}\t{side}\t{yaw}\t{(solid?1:0)}\t{area}\t{light:F6}\t{ratio:F6}\t{off:F6}"));
                    }
                }
                finally{surface->Release();}
            }
        }
        File.WriteAllLines(Path.Combine(folder,aa?"veil-msaa.tsv":"veil-single.tsv"),rows);
        Console.WriteLine($"OK thunder mantle: {rows.Count-1} silhouette exposures, antialias={aa}.");
    }
}
