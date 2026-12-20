using System.Numerics;

namespace Kinesis;

internal readonly record struct StagePose(PerformanceTime Time, Matrix4x4 Root,Vector3 Left,Vector3 Right,long Stamp)
{
    // Apply the common height correction to the entire performance, including
    // free props and overhead marks. Wrist transforms already contain it.
    internal static StagePose ForBody(PerformanceTime t,Matrix4x4 root,Vector3 left,Vector3 right,long stamp,
        float ratio,Vector3 trim)
    {
        if(ratio==1 && trim==Vector3.Zero)return new(t,root,left,right,stamp);
        var placement=Matrix4x4.CreateScale(ratio)*Matrix4x4.CreateTranslation(trim)*root;
        return new(t,placement,(left-trim)/ratio,(right-trim)/ratio,stamp);
    }
}
internal readonly record struct DrawPart(int Mesh,int Texture,Matrix4x4 Transform,Vector4 Tint);

// Use source space for free objects. Near a grip, carry the delta between
// the authored wrists and the evaluated local rig. The shift fades off
// smoothly for a throw, so a released knife is not pulled back to the hand.
internal sealed class Scene(Performance data)
{
    internal readonly DrawPart[] Items=new DrawPart[data.MaximumDraws];
    internal int Count {get;private set;}
    private readonly int cup=Array.FindIndex(data.Models,m=>m.Name=="cup");
    private readonly int[] lids=Enumerable.Range(0,6).Select(i=>Array.FindIndex(data.Models,m=>m.Name=="cap"+i)).ToArray();
    internal static Vector3 Grip(Vector3 p,Vector3 l,Vector3 r,Vector3 left,Vector3 right)
    {
        static float W(float d)=>1-MotionMath.Ease((d-.094f)/.101f);
        float a=W((p-l).Length()),b=W((p-r).Length());
        var delta=((left-l)*a+(right-r)*b)/MathF.Max(1,a+b);
        if(!float.IsFinite(delta.LengthSquared()))return default;
        return delta/Math.Max(1,delta.Length()/.072f);
    }
    private void Solid(int id,Matrix4x4 transform,float alpha)
    {
        if(id<0)return;
        Items[Count++]=new(id,data.Models[id].Texture,transform,new(1,1,1,alpha));
    }
    internal int Evaluate(in StagePose pose,Quaternion camera)
    {
        Count=0;
        if(!pose.Time.Valid || !pose.Time.Loop)return 0;
        float f=pose.Time.Frame;
        foreach(var prop in data.Actors)
        {
            float t=f-prop.Start;
            if(t<0 || t>=prop.Keys.Length-1)continue;
            int n=(int)t;
            float x=t-n;
            var a=prop.Keys[n];var b=prop.Keys[n+1];
            float alpha=float.Lerp(a.Alpha,b.Alpha,x);
            if(alpha<.008f)continue;
            var p=Vector3.Lerp(a.P,b.P,x);
            p+=Grip(p,Vector3.Lerp(a.Left,b.Left,x),Vector3.Lerp(a.Right,b.Right,x),pose.Left,pose.Right);
            var matrix=Matrix4x4.CreateScale(Vector3.Lerp(a.Scale,b.Scale,x))*
                Matrix4x4.CreateFromQuaternion(Quaternion.Slerp(a.Q,b.Q,x))*Matrix4x4.CreateTranslation(p)*pose.Root;
            Solid(prop.Mesh,matrix,alpha);
            if(prop.Mesh==cup)
            {
                int lid=f switch { <5140=>0,<5142=>1,<5144=>2,<5150=>3,<5158=>4,_=>5 };
                Solid(lids[lid],matrix,alpha);
            }
        }
        var basis=Matrix4x4.CreateFromQuaternion(camera);
        float unit=new Vector3(pose.Root.M11,pose.Root.M12,pose.Root.M13).Length();
        foreach(var m in data.Marks)
        {
            float t=(f-m.Start)*.5f;
            if(t<0 || t>=m.Keys.Length-1)continue;
            int n=(int)t;
            float x=t-n;
            var a=m.Keys[n];var b=m.Keys[n+1];
            float alpha=float.Lerp(a.Alpha,b.Alpha,x);
            if(alpha<.008f)continue;
            var pos=Vector3.Transform(Vector3.Lerp(a.P,b.P,x),pose.Root);
            var frame=Matrix4x4.CreateScale(unit*float.Lerp(a.Size,b.Size,x))*
                Matrix4x4.CreateRotationZ(float.Lerp(a.Angle,b.Angle,x))*basis*Matrix4x4.CreateTranslation(pos);
            Items[Count++]=new(-1,m.Texture,frame,new(m.Tint,Math.Min(1,alpha)));
        }
        return Count;
    }
}

// Bind by name AND parent. Keep the animator's translations and scale, then
// compose a small local additive offset. Avoid accumulating on a held pose.
internal sealed class FaceLayer(Performance show)
{
    private readonly int[] map=new int[show.Face.Length];
    private readonly PortraitKey[] deltas=new PortraitKey[show.Face.Length];
    private readonly BonePose[] saved=new BonePose[show.Face.Length], applied=new BonePose[show.Face.Length];
    private bool last;
    internal bool Ready {get;private set;}
    internal string Mismatch {get;private set;}="";
    internal void Clear(){Ready=last=false;}
    internal bool Bind(IReadOnlyDictionary<string,int> lookup,string?[] names,ReadOnlySpan<short> parents)
    {
        Clear();Mismatch="size";
        if(names.Length!=parents.Length)return false;
        for(int j=0;j<map.Length;j++)
        {
            var spec=show.Face[j];
            if(!lookup.TryGetValue(spec.Name,out int slot) || slot<=0 || slot>=names.Length ||
               parents[slot]<0 || parents[slot]>=names.Length || names[parents[slot]]!=spec.Parent)
            {
                string? actual=slot>0 && slot<names.Length && parents[slot]>=0 && parents[slot]<names.Length ?
                    names[parents[slot]]:null;
                Mismatch=$"{spec.Name}@{slot}: {actual??"missing"} -> {spec.Parent}";
                return false;
            }
            map[j]=slot;
        }
        Mismatch="";return Ready=true;
    }
    internal void Reset()=>last=false;
    internal int Slot(int index)=>map[index];
    internal bool Open(PerformanceTime t)
    {
        if(Ready && show.SampleFace(t,deltas))return true;
        last=false;
        return false;
    }
    internal int Count=>map.Length;
    internal void Compose(ReadOnlySpan<BonePose> raw,ReadOnlySpan<Vector3> scales,PoseEdits stage)
    {
        for(int j=0;j<map.Length;j++)
        {
            var b=raw[j];
            if(last && (b.Offset-applied[j].Offset).LengthSquared()<1e-16f &&
                Quaternion.Subtract(b.Rotation,applied[j].Rotation).LengthSquared()<1e-12f)b=saved[j];
            saved[j]=b;
            var x=deltas[j];
            var off=b.Offset+Vector3.Transform(x.P*scales[j],b.Rotation);
            var pose=new BonePose(Quaternion.Normalize(b.Rotation*x.Q),off);
            stage.Put(map[j],pose,true);
            applied[j]=pose;
        }
        last=true;
    }
}
