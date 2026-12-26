using Kinesis;
using System.Numerics;

internal static unsafe partial class Program
{
    // The client draws the native solids. Verify that our pass keeps only
    // billboards, and that a lost lease restores the exact independent pass.
    private static void TestPropHandoff(Performance data)
    {
        const int size=512;
        using var gpu=new GpuScene(data,device);
        var scene=new Scene(data);
        var clear=Occluder(1,1,false);
        var closer=Occluder(0,0,false);
        using var report=new StreamWriter(Path.Combine(folder,"prop-composition.tsv"));
        report.WriteLine("photo\tframe\tmodels\tmarks\tfallbackPixels\tmarkPixels\trestored");
        int cases=0,mixed=0,solo=0;
        HashSet<int> seen=new();
        try
        {
            foreach(bool photo in new[]{false,true})
            foreach(int f in new[]{3045,2810,4829,4854,4928,4966,5139,5140,5142,5144,5150,5158,5297,5380})
            {
                var pose=new StagePose(new(Node.Story,7,2,f),Matrix4x4.Identity,new(4),new(4),1,Photo:photo);
                int total=scene.Evaluate(pose,Quaternion.Identity);
                int count=scene.Items.Take(total).Count(x=>x.Mesh>=0);
                Check(count>0,"expected a solid");
                var mid=Vector3.Zero;
                for(int j=0;j<total;j++)
                {
                    if(j<count)seen.Add(scene.Items[j].Mesh);
                    mid+=scene.Items[j].Transform.Translation;
                }
                mid/=total;
                float width=.7f;
                for(int j=0;j<total;j++)
                    width=Math.Max(width,Vector3.Distance(mid,scene.Items[j].Transform.Translation)*2.1f+.55f);
                var view=Matrix4x4.CreateLookAt(mid+new Vector3(photo?-1.1f:.7f,.45f,2.2f),mid,Vector3.UnitY);
                var projection=Matrix4x4.CreateOrthographic(width,width,.01f,10);
                var before=new byte[size*size];var after=new byte[size*size];
                Check(gpu.Draw(context,clear,pose,view,projection,size,size)!=0 && gpu.HasSolid,"missing fallback");
                int pixels=Pixels(gpu,"",before);
                nint marks=gpu.Draw(context,clear,pose,view,projection,size,size,null,default,true);
                Check(!gpu.HasSolid && gpu.HasMarkers==(total!=count) && (marks!=0)==(total!=count),"native mask");
                int remain=marks!=0?Pixels(gpu,""):0;
                if(marks==0)solo++;
                else
                {
                    Check(gpu.Draw(context,closer,pose,view,projection,size,size,null,default,true)!=0 &&
                        Pixels(gpu,"")==0,"unoccluded marker");
                    if(remain>0)mixed++;
                }
                Check(gpu.Draw(context,clear,pose,view,projection,size,size)!=0 && gpu.HasSolid,"fallback transition");
                int restored=Pixels(gpu,"",after);
                Check(restored==pixels && pixels>0 && before.AsSpan().SequenceEqual(after),"restored alpha");
                report.WriteLine($"{photo}\t{f}\t{count}\t{total-count}\t{pixels}\t{remain}\t{restored}");
                cases++;
            }
            Check(cases==28 && seen.Count==14 && mixed>=12 && solo>=6,"handoff coverage");
            Console.WriteLine($"OK prop composition: {cases} WARP transitions, {seen.Count} models, {mixed} with visible icons, {solo} no overlay, identical restored alpha.");
        }
        finally{clear->Release();closer->Release();}
    }
}
