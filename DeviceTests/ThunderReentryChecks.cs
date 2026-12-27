using System.Numerics;
using Kinesis;
using TerraFX.Interop.DirectX;
using static System.MathF;

internal static unsafe partial class Program
{
    private static Vector3[] Locations(ThunderBody b) =>
        [b.Hip, (b.Hip+b.Neck)*.5f, b.Neck, b.Head,
         b.LeftShoulder,b.RightShoulder,b.LeftElbow,b.RightElbow,b.LeftHand,b.RightHand,
         (b.Hip+b.LeftKnee)*.5f,(b.Hip+b.RightKnee)*.5f,b.LeftKnee,b.RightKnee,b.LeftFoot,b.RightFoot];

    // Fit to one takeoff and compare the reconstructed light to independently
    // evaluated return poses, including a non-uniform change in proportions.
    private static ThunderReentry Fit(MotionBank bank,Side side,int serial,float armScale=1)
    {
        var rig=new ThunderReentry(bank.Joints);
        var source=ThunderClock.Sample(bank.Thunder!,serial,side,.041,-1,0,ThunderMode.Surge);
        var pos=new Vector3[106];var rot=new Quaternion[106];
        ThunderFigure(bank,source.Ride,pos,rot,armScale);
        var map=rig.Chain.Select(x=>bank.Joints[x.Channel].Index).ToArray();
        var turn=Quaternion.CreateFromYawPitchRoll(-.84f,.09f,.04f);
        var joints=map.Select(j=>Vector3.Transform(pos[j],turn)+new Vector3(.12f,.043f,.01f)).ToArray();
        var basis=map.Select(j=>turn*rot[j]).ToArray();
        Check(!rig.Measure(0,joints,basis) && !rig.Measure(serial,joints,[]) &&
            !rig.Measure(serial,joints,new Quaternion[basis.Length]) && !rig.Ready(serial),"accepted invalid light rig");
        Check(rig.Measure(serial,joints,basis) && rig.Ready(serial),"failed live light fit");
        return rig;
    }

    private static void TestReentry(MotionBank bank)
    {
        float worst=0;
        int count=0;
        const int serial=345;
        foreach(float arm in new[]{.88f,1f,1.14f})
        foreach(var side in new[]{Side.Left,Side.Right})
        {
            var rig=Fit(bank,side,serial,arm);
            foreach(var mode in new[]{ThunderMode.Stand,ThunderMode.Jog,ThunderMode.Sprint})
            foreach(bool photo in new[]{true,false})
            foreach(float time in new[]{0f,.016f,.033f,.050f,.059f})
            foreach(float scale in new[]{.76f,1.24f})
            {
                const float yaw=2.99f,from=-1.67f;
                var a=ThunderClock.Sample(bank.Thunder!,serial,side,4+time,time,yaw,mode);
                var root=Matrix4x4.CreateScale(scale)*Matrix4x4.CreateFromYawPitchRoll(from,
                    photo?.29f:0,photo?-.11f:0)*Matrix4x4.CreateTranslation(124,-17,82);
                var shot=new StagePose(new(Node.Stride,serial,1,0,a),root,default,default,1,Photo:photo);
                var expect=ThunderFigure(bank,a.Ride,armScale:arm).Transform(Matrix4x4.CreateRotationY(yaw-from));
                var actor=new VeilTarget(5,8,10,photo?(ushort)PhotoOwner.Slot:(ushort)0);
                var input=new FrameInput(.016f,new(124,82),-17,scale,from,from,0,default,StrideKey.Forward);
                var takeoff=ThunderClock.Sample(bank.Thunder!,serial,side,.070,-1,from,ThunderMode.Surge);
                var frame=new AnimationFrame(new(Node.Stride,Gait.Sprint,default,side,serial),default,0,
                    default,default,input,default,0,0,false,Aerial:takeoff);
                var carry=new ThunderCarry();
                carry.Bind(actor,frame,shot with {Time=PerformanceTime.At(frame)});
                var release=frame with {Aerial=a,Input=input with {Position=new(126,82)}};
                Check(carry.Continue(actor,release,2,out var entry,rig) && entry.Body.Valid &&
                    entry.Photo==photo && entry.Root.Translation.X==126,"no carried return light");
                Check(!carry.Continue(actor with {Model=99},release,3,out _,rig) &&
                    !carry.Continue(actor,release with {Aerial=a with {Serial=serial+1}},3,out _,rig) &&
                    carry.Continue(actor,release,2,out var bare) && !bare.Body.Valid,"unverified return");
                var answer=entry.Body;
                var err=Locations(answer).Zip(Locations(expect),Vector3.Distance).Max()*scale;
                worst=Max(worst,err);
                bool Missing(AerialFrame other)=>!rig.Predict(shot with {Time=shot.Time with {Aerial=other}},from).Valid;
                Check(Missing(a with {Serial=serial+1}) && Missing(a with {Release=.060f}) &&
                    Missing(a with {Release=-1}) && Missing(a with {Thunder=ThunderMode.None}) &&
                    !rig.Predict(shot with {Body=expect},from).Valid,"light leaked into live or unrelated pose");
                count++;
            }
            rig.Reset();
            Check(!rig.Ready(serial),"old light fit survived reset");
        }
        Check(worst<.00005f,$"first light misaligned {worst}");
        Console.WriteLine(FormattableString.Invariant($"OK thunder reentry: {count} poses, max error={worst:E2}."));
    }

    // Close 43:18 rear views. Move curved surfaces towards the camera to
    // stand in for outer layers of hair and cloth. Remove depth samples as
    // the model fades, leaving a real background in the gaps.
    private static void TestCloseLight(MotionBank bank,GpuScene gpu,bool aa)
    {
        const int w=860,h=360;
        var proj=Matrix4x4.CreatePerspectiveFieldOfView(1.02f,(float)w/h,.1f,80);
        var reverse=proj;
        reverse.M33=0;reverse.M43=.1f;
        var rows=new List<string>{"aa\texit\tms\tside\tangle\tpoints\tlight\tarms\tlegs\tshell\twall"};
        var output=new byte[w*h*4];
        double lowest=1,most=0;
        foreach(var side in new[]{Side.Left,Side.Right})
        foreach(float angle in new[]{2.61f,3.12f,-2.48f})
        {
            int serial=930+rows.Count;
            var fit=Fit(bank,side,serial);
            foreach(bool exit in new[]{false,true})
            foreach(int ms in exit?new[]{0,28,63,125,174}:new[]{17,24,44,77,94})
            {
                float t=ms*.001f;
                var a=ThunderClock.Sample(bank.Thunder!,serial,side,exit?4+t:t,exit?t:-1,0,
                    exit?ThunderMode.Stand:ThunderMode.Surge);
                var body=ThunderFigure(bank,a.Ride);
                var pose=new StagePose(new(Node.Stride,serial,1,0,a),Matrix4x4.Identity,default,default,1);
                pose=pose with {Body=exit && ms<28?fit.Predict(pose,0):body};
                var points=Locations(body);
                var target=body.Hip with {Y=(points.Min(v=>v.Y)+points.Max(v=>v.Y))*.5f};
                var eye=target+new Vector3(2.05f*Sin(angle),.47f,2.05f*Cos(angle));
                var view=Matrix4x4.CreateLookAt(eye,target,Vector3.UnitY);
                var scene=ProxyDepth(body,view,proj,w,h,scale:1.18f);
                float wall=0;
                for(int i=0;i<scene.Length;i++)
                {
                    if(scene[i]>=1){scene[i]=.1f/14;continue;}
                    float raised=.18f+.044f*Sin((i%w)*.049f+(i/w)*.022f);
                    float z=proj.M43/(scene[i]+proj.M33)-raised;
                    float front=.1f/z;
                    wall=Max(wall,front);
                    int keep=exit?(ms==0?0:ms==28?5:15):(ms>90?5:ms>=77?10:15);
                    int tile=((i%w)*3+(i/w)*7)&15;
                    scene[i]=tile<keep?front:.1f/14;
                }
                void Draw()
                {
                    var depth=UploadDepth(scene,w,h);
                    try
                    {
                        Check(gpu.Draw(context,depth,pose,view,reverse,w,h)!=0 && gpu.LastDepth,"no depth");
                        Pixels(gpu,"",null,output);
                    }
                    finally{depth->Release();}
                }
                Draw();
                var samples=new List<double>();
                foreach(var p in points)
                {
                    var q=Vector4.Transform(new Vector4(p,1),view*reverse);
                    int x=(int)((1+q.X/q.W)*.5f*w),y=(int)((1-q.Y/q.W)*.5f*h);
                    Check(x>=0 && x<w && y>=0 && y<h,$"close framing {side} {angle} {exit} {ms} {x} {y}");
                    samples.Add(Light(output,y*w+x));
                }
                double light=samples.Average(),arms=samples.Skip(4).Take(6).Average(),legs=samples.Skip(10).Average();
                double lit=0;int n=0;
                for(int i=0;i<scene.Length;i++)
                    if(scene[i]>.01f){lit+=Light(output,i);n++;}
                double shell=n==0?0:lit/n;
                // Even the nearest simulated sleeve must be behind the wall.
                // Keep this plane close enough to overlap the enlarged volume.
                double blocked=0;
                if(ms is 44 or 63)
                {
                    for(int i=0;i<scene.Length;i++)scene[i]=wall+.0006f+.000002f*(i%w);
                    Draw();
                    for(int i=0;i<scene.Length;i++)blocked+=Light(output,i);
                    blocked/=scene.Length;
                    most=Math.Max(most,blocked);
                }
                Check(light>.70 && arms>.64 && legs>.60 && blocked<.026 &&
                    (exit && ms==0 || shell>.69),"missed close surface or lit the near wall");
                if(ms==44 || exit && ms==0)Check(light>.89 && legs>.83,"late or missing flash");
                lowest=Math.Min(lowest,light);
                rows.Add(FormattableString.Invariant($"{(aa?1:0)}\t{(exit?1:0)}\t{ms}\t{side}\t{angle}\t{samples.Count}\t{light:F5}\t{arms:F5}\t{legs:F5}\t{shell:F5}\t{blocked:F6}"));
            }
        }
        File.WriteAllLines(Path.Combine(folder,aa?"close-msaa.tsv":"close-single.tsv"),rows);
        Console.WriteLine(FormattableString.Invariant($"OK thunder close: {rows.Count-1} views, antialias={aa}, min={lowest:F5}, wall={most:F6}."));
    }
}
