using System.Numerics;
using System.Diagnostics;
using Kinesis;
using TerraFX.Interop.DirectX;

internal static unsafe partial class Program
{
    // Exercise the actual compositing shaders with a 1.6 m foreground
    // and 7 m background. A native staff must leave only the wind layer.
    private static void TestSceneHandoff(MotionBank bank,Performance show)
    {
        const uint w=768,h=432;
        int count=0,changed=0,occluded=0;
        using var table=new StreamWriter(Path.Combine(folder,"scene-exposure.tsv"));
        table.WriteLine("side\treverse\tsamples\tnative\tvisible\tsplit\tfullyBlocked\tleaks\tchanged\tradius");
        foreach(bool aa in new[]{false,true})
        {
            using var gpu=new GpuScene(show,device,aa);
            foreach(var side in Enum.GetValues<Side>())
            foreach(bool reversed in new[]{false,true})
            foreach(bool native in new[]{false,true})
            {
                var f=StaffClock.Sample(bank.Staff!,count+1,side,1.12,-1,0,0);
                var k=f.Prop;
                long tick=Stopwatch.Frequency,step=tick/60;
                var pose=new StagePose(new(Node.Stride,f.Serial,1,67,f),Matrix4x4.Identity,k.Left,k.Right,tick,default,Quaternion.Identity);
                var centre=k.Offset+Vector3.Transform(new Vector3(.022f,.891f,0),k.Rotation);
                var view=Matrix4x4.CreateLookAt(centre+new Vector3(3,.32f,.08f),centre,Vector3.UnitY);
                Check(Scene.TryStaffTransform(pose,out var shaft),"valid mount");
                var range=show.Models[0].Vertices.Select(v=>-Vector3.Transform(v.Position,shaft*view).Z);
                Check(range.Min()>1.65f && range.Max()<6.95f,$"plane intersects {side} {range.Min()} {range.Max()}");
                var proj=Matrix4x4.CreatePerspectiveFieldOfView(.44f,16f/9,.1f,200);
                if(reversed){proj.M33=-1-proj.M33;proj.M43=-proj.M43;}
                float Z(float distance)=>-proj.M33+proj.M43/distance;
                var clear=Occluder(Z(7),Z(7),false);
                var split=Occluder(Z(7),Z(1.6f),true);
                var wall=Occluder(Z(1.6f),Z(1.6f),false);
                try
                {
                    var vp=view*proj;
                    int Render(ID3D11ShaderResourceView* depth,in StagePose shot,Matrix4x4 projection,byte[] pixels)
                    {
                        Check(gpu.Draw(context,depth,shot,view,proj,w,h,projection,default,native)!=0,"scene pass missing");
                        Check(gpu.HasSolid==!native && gpu.HasMarkers && gpu.WindBatches==1,"duplicated or missing staff");
                        return Pixels(gpu,"",pixels);
                    }
                    var baseline=new byte[w*h];var moving=new byte[w*h];var scratch=new byte[w*h];
                    int open=Render(clear,pose,vp,scratch);
                    int still=Render(split,pose,vp,baseline);
                    Check(gpu.MotionRadius==0 && open>15 && still<open,"stationary or depth plane");
                    Render(split,pose with {Stamp=tick+step},vp*Matrix4x4.CreateTranslation(-.032f,-.009f,0),scratch);
                    int visible=Render(split,pose with {Stamp=tick+2*step},vp,moving);
                    float radius=gpu.MotionRadius;
                    Check(radius>.5f && radius<=3.101f,"moving exposure");
                    int leak=0,diff=0,front=0,maxOutside=0;
                    for(int i=0;i<moving.Length;i++)
                    {
                        if((i%w<w/2 || baseline[i]==0) && moving[i]!=0)leak++;
                        if(i%w<w/2 && moving[i]!=0)front++;
                        if(baseline[i]==0)maxOutside=Math.Max(maxOutside,(int)moving[i]);
                        if(moving[i]!=baseline[i])diff++;
                    }
                    int hidden=Render(wall,pose with {Stamp=tick+3*step},vp,scratch);
                    Check(hidden==0 && leak==0 && scratch.All(x=>x==0),$"air bleeds through foreground: {side} reversed={reversed} native={native} aa={aa} hidden={hidden}/{scratch.Max()} leak={leak} front={front} outside={maxOutside}");
                    var hold=pose with {Stamp=tick+4*step,Photo=true};
                    Render(split,hold,vp,scratch);
                    Check(gpu.MotionRadius==0,"photo exposure");
                    Render(split,pose with {Stamp=tick+5*step},vp,scratch);
                    Check(gpu.MotionRadius==0,"photo exit retained history");
                    if(native)Check(gpu.Draw(context,null,pose,view,proj,w,h,vp,default,true)==0,"unmasked native wind");
                    table.WriteLine($"{side}\t{reversed}\t{gpu.Samples}\t{native}\t{open}\t{visible}\t{hidden}\t{leak}\t{diff}\t{radius:F3}");
                    changed+=diff;occluded+=open-still;count++;
                }
                finally{clear->Release();split->Release();wall->Release();}
            }
        }
        Check(count==16 && changed>400 && occluded>100,"no active shutter or occluder");
        Console.WriteLine($"OK scene composition: {count} native/independent passes, {changed} filtered samples, no duplicate shaft, zero foreground leaks.");
    }
}
