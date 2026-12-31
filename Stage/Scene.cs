using System.Numerics;

namespace Kinesis;

internal readonly record struct StagePose(PerformanceTime Time, Matrix4x4 Root,Vector3 Left,Vector3 Right,long Stamp,
    Vector3 Seat=default,Quaternion Pelvis=default,bool Photo=false)
{
    internal ThunderBody Body {get;init;}
    internal Quaternion RightRotation {get;init;}
    internal float HandSize {get;init;}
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
internal enum LightKind { None, Icon, Halo, Sparks, Wisp, Flare, Mist,
    Arc, Bolt, Glyph, Projector, Scatter, Silk, Jade, Familiar, Seal, Corona, Stream, Facade, Lantern, Radiance, Electric, Veil,
    Filament, Fracture, SparkDust }
internal readonly record struct DrawPart(int Mesh,int Texture,Matrix4x4 Transform,Vector4 Tint,
    LightKind Light=LightKind.None,float Phase=0);

// Use source space for free objects. Near a grip, carry the delta between
// the authored wrists and the evaluated local rig. The shift fades off
// smoothly for a throw, so a released knife is not pulled back to the hand.
internal sealed class Scene(Performance data)
{
    internal readonly DrawPart[] Items=new DrawPart[data.MaximumDraws];
    internal int Count {get;private set;}
    private readonly StormLight? lightning=data.Thunder is {} storm?new(storm):null;
    private readonly StaffLight? wind=data.HasStaff?new():null;
    private readonly int cup=Array.FindIndex(data.Models,m=>m.Name=="cup");
    private readonly int knifeMesh=Array.FindIndex(data.Models,m=>m.Name=="s62");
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
    internal static bool TryStaffTransform(in StagePose pose,out Matrix4x4 mount)
    {
        mount=default;
        var flight=pose.Time.Aerial;
        if(!pose.Time.Valid || !(flight.Opacity is >.002f and <=1.001f) ||
           !flight.Active || !(pose.Pelvis.LengthSquared() is >.98f and <1.02f))return false;
        var k=flight.Prop;
        var axis=Quaternion.Normalize(pose.Pelvis*k.Rotation);
        var origin=pose.Seat+Vector3.Transform(k.Offset,pose.Pelvis);
        // The pelvis is the seat, not either wrist. Correct the common error
        // of the live hands by a bounded amount for different arm proportions.
        var delta=(pose.Left+pose.Right)*.5f-pose.Seat-Vector3.Transform((k.Left+k.Right)*.5f,pose.Pelvis);
        if(float.IsFinite(delta.LengthSquared()))
            origin+=delta*(k.Grip*flight.Weight/Math.Max(1,delta.Length()/.034f));
        mount=Matrix4x4.CreateFromQuaternion(axis)*Matrix4x4.CreateTranslation(origin)*pose.Root;
        return float.IsFinite(mount.Translation.LengthSquared()) && float.IsFinite(mount.GetDeterminant());
    }
    private int DrawStaff(in StagePose pose,Quaternion camera)
    {
        if(!TryStaffTransform(pose,out var mount))return 0;
        Solid(0,mount,pose.Time.Aerial.Opacity);

        Count=wind!.Emit(Items,Count,mount,camera,pose);
        return Count;
    }
    // Both renderers share these actor samples, including the six discrete
    // lid states and the hand-to-free-flight transition.
    internal int EvaluateProps(in StagePose pose,float wristFrame=-1)
    {
        Count=0;
        if(data.HasStaff || !pose.Time.Valid || !pose.Time.Loop)return 0;
        float f=pose.Time.Frame;
        if(data.Dagger is {} blade)
        {
            if(blade.Sample(pose,wristFrame,out var transform,out _,out float opacity))
                Solid(0,transform,opacity);
            return Count;
        }
        bool resample=wristFrame>=0 && wristFrame!=f;
        Vector3 dl=default,dr=default;
        if(resample)
        {
            // The framework tick submits the next pose after placement.
            // Compare the measured wrists with their own authored frame and
            // carry just the rig correction onto the new pose. Tracks share
            // reference wrists, including when a new object appears mid-cut.
            foreach(var track in data.Actors)
            {
                float wt=wristFrame-track.Start;
                if(wt<0 || wt>track.Keys.Length-1)continue;
                int j=Math.Min((int)wt,track.Keys.Length-2);
                ref readonly var c=ref track.Keys[j];
                ref readonly var d=ref track.Keys[j+1];
                dl=pose.Left-Vector3.Lerp(c.Left,d.Left,wt-j);
                dr=pose.Right-Vector3.Lerp(c.Right,d.Right,wt-j);
                break;
            }
        }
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
            var l=Vector3.Lerp(a.Left,b.Left,x);var r=Vector3.Lerp(a.Right,b.Right,x);
            var q=Quaternion.Slerp(a.Q,b.Q,x);
            if(prop.Mesh==knifeMesh && data.Knife is {} knife)
            {
                // Only the right hand drives the knife. At release the
                // authored flight takes over both position and orientation.
                if(f<KelubiGrip.Free)
                {
                    var palm=knife.Wrist(f);
                    var measured=pose.RightRotation;
                    if(measured.LengthSquared() is >.9f and <1.1f)
                        palm=resample?Quaternion.Normalize(measured*Quaternion.Conjugate(knife.Wrist(wristFrame))*palm):measured;
                    float size=pose.HandSize is >=.83f and <=1.23f?pose.HandSize:1;
                    var delta=resample?dr:pose.Right-r;
                    var wrist=delta.LengthSquared()<.36f?r+delta:r;
                    float h=KelubiGrip.Held(f);
                    p=Vector3.Lerp(p,wrist+Vector3.Transform(KelubiGrip.Offset*size,palm),h);
                    q=Quaternion.Slerp(q,Quaternion.Normalize(palm*KelubiGrip.Grip),h);
                }
            }
            else
            {
                var shift=Grip(p,l,r,resample?l+dl:pose.Left,resample?r+dr:pose.Right);
                // When the hands cross, let the left hand alone hold the can.
                if(prop.Mesh==cup && data.Knife!=null)
                    shift=Vector3.Lerp(shift,MotionMath.Limit(resample?dl:pose.Left-l,.10f),KelubiGrip.Contact(f));
                p+=shift;
            }
            var matrix=Matrix4x4.CreateScale(Vector3.Lerp(a.Scale,b.Scale,x))*
                Matrix4x4.CreateFromQuaternion(q)*Matrix4x4.CreateTranslation(p)*pose.Root;
            Solid(prop.Mesh,matrix,alpha);
            if(prop.Mesh==cup)
            {
                int lid=f switch { <5140=>0,<5142=>1,<5144=>2,<5150=>3,<5158=>4,_=>5 };
                Solid(lids[lid],matrix,alpha);
            }
        }
        return Count;
    }
    internal int Evaluate(in StagePose pose,Quaternion camera,bool nativeProps=false)
    {
        Count=0;
        if(!pose.Time.Valid)return 0;
        if(lightning!=null)return Count=lightning.Draw(Items,pose,camera);
        if(data.HasStaff)return DrawStaff(pose,camera);
        if(!pose.Time.Loop)return 0;
        Vector3 displacement=default;
        if(data.Dagger is {} blade)
        {
            // Native drawing replaces only the blade. Its trails are emitted here
            // even while a temporary scene owns the solid or GPose is paused.
            if(!blade.Sample(pose,-1,out var transform,out displacement,out float opacity))return 0;
            if(!nativeProps)Solid(0,transform,opacity);
        }
        else if(!nativeProps)EvaluateProps(pose);
        float f=pose.Time.Frame;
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
            var pos=Vector3.Transform(Vector3.Lerp(a.P,b.P,x)+displacement,pose.Root);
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
    internal RossiDagger? Dagger=>show.Dagger;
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
            if(last)
            {
                bool heldP=(b.Offset-applied[j].Offset).LengthSquared()<1e-16f;
                bool heldQ=Quaternion.Subtract(b.Rotation,applied[j].Rotation).LengthSquared()<1e-12f;
                // A blink can refresh just the rotation of a held bone. Never
                // add Rossi's offset a second time to the untouched component.
                if(show.Dagger!=null)
                {
                    heldQ|=Quaternion.Add(b.Rotation,applied[j].Rotation).LengthSquared()<1e-12f;
                    b=new(heldQ?saved[j].Rotation:b.Rotation,heldP?saved[j].Offset:b.Offset);
                }
                else if(heldP && heldQ)b=saved[j];
            }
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
