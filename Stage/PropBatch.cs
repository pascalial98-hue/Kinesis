using System.Numerics;

namespace Kinesis;

// Physical models only. A timeline window shares a single temporary lease,
// and changes visibility as a unit once every model and material is ready.
internal sealed class PropBatch
{
    internal readonly string[] Paths,Models;
    internal readonly PropMount[] Poses;
    internal readonly int Start,End;
    private readonly int[] indices;
    internal PropBatch()
    {
        indices=[0];Models=[StaffArchive.Model];Paths=StaffArchive.Paths;Poses=new PropMount[1];
    }
    private PropBatch(int start,int end,int[] meshes,bool dagger)
    {
        Start=start;End=end;indices=meshes;
        Models=dagger?[PropArchive.DaggerPaths[0]]:meshes.Select(i=>PropArchive.Models[i]).ToArray();
        Paths=dagger?PropArchive.DaggerPaths:PropArchive.Dependencies(meshes);
        Poses=new PropMount[meshes.Length];
    }
    internal bool Contains(in PerformanceTime t)=>t.Loop && t.Frame>=Start && t.Frame<End;

    // Adjacent actors form one scene, including the initial tool flourish.
    // A paused GPose or a seek can enter at any point without prior ticks.
    internal static PropBatch[] Windows(Performance show)
    {
        const int lead=90; // 1.5 s on the source timeline
        PropArchive.Validate(show);
        var windows=new List<PropBatch>();
        var sorted=show.Actors.OrderBy(x=>x.Start).ToArray();
        int cursor=0;
        while(cursor<sorted.Length)
        {
            int start=Math.Max(0,sorted[cursor].Start-lead),end=sorted[cursor].Start;
            var meshes=new SortedSet<int>();
            while(cursor<sorted.Length && sorted[cursor].Start-lead<=end)
            {
                var prop=sorted[cursor++];
                meshes.Add(prop.Mesh);
                if(show.Models[prop.Mesh].Name=="cup")
                    for(int i=0;i<show.Models.Length;i++)
                        if(show.Models[i].Name.StartsWith("cap",StringComparison.Ordinal))meshes.Add(i);
                end=Math.Max(end,prop.Start+prop.Keys.Length-1);
            }
            windows.Add(new(start,end,meshes.ToArray(),show.Dagger!=null));
        }
        return windows.ToArray();
    }
    internal bool Sample(Scene? scene,in StagePose pose,float wristFrame)
    {
        if(scene==null)return PropMount.Take(pose,out Poses[0]);
        var p=pose.Root.Translation;
        if(!(p.LengthSquared()<1e10f))return false;
        Array.Fill(Poses,new PropMount(p,Quaternion.Identity,Vector3.One,0));
        int count=scene.EvaluateProps(pose,wristFrame);
        for(int i=0;i<count;i++)
        {
            ref readonly var draw=ref scene.Items[i];
            int index=Array.IndexOf(indices,draw.Mesh);
            if(index<0 || Poses[index].Opacity>0 ||
               !PropMount.FromMatrix(draw.Transform,draw.Tint.W,.0001f,out Poses[index]))return false;
        }
        return true;
    }
}
