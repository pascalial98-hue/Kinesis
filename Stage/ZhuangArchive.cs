using System.Numerics;
using System.Runtime.InteropServices;

namespace Kinesis;

internal readonly record struct Articulation(Vector4 X,Vector4 Y,Vector4 Z)
{
    internal static Articulation At(in Articulation a,in Articulation b,float w)=>new(
        Vector4.Lerp(a.X,b.X,w),Vector4.Lerp(a.Y,b.Y,w),Vector4.Lerp(a.Z,b.Z,w));
}
internal readonly record struct WidgetKey(Vector3 Anchor,float Alpha,Vector3 Left,Vector3 Right);
internal sealed record WidgetRig(int Start,int Bones,WidgetKey[] Keys,Articulation[] BonesAt)
{
    internal float Cursor(float frame)=>Math.Clamp(frame-Start,0,Keys.Length-1);
    internal int Sample(float f,out float w)
    {
        int i=Math.Min((int)f,Keys.Length-2);
        w=f-i;
        return i;
    }
    internal WidgetKey At(float frame)
    {
        if(frame<Start || frame>Start+Keys.Length-1)return default;
        int i=Sample(frame-Start,out var w);
        ref readonly var a=ref Keys[i];
        ref readonly var b=ref Keys[i+1];
        return new(Vector3.Lerp(a.Anchor,b.Anchor,w),float.Lerp(a.Alpha,b.Alpha,w),
            Vector3.Lerp(a.Left,b.Left,w),Vector3.Lerp(a.Right,b.Right,w));
    }
}

// The companion and the silk have weighted vertices. The device also has
// nine moving pieces. Their shaders consume only the sampled matrices from
// these tracks, never addresses or bone indices from a player's skeleton.
internal sealed class ZhuangArchive
{
    internal readonly WidgetRig[] Widgets=new WidgetRig[3];
    internal readonly Vector4[] Spine,Gate;
    internal readonly Vector2[] Branch,Height,Landing,Beats;
    internal readonly float[] Rim;
    internal readonly Vector3[] Left,Right;
    internal ZhuangArchive(Performance show,BinaryReader r)
    {
        void Check(bool ok)
        {
            if(!ok)throw new InvalidDataException("Invalid Zhuang Fangyi stage");
        }
        T[] Values<T>(int count) where T:unmanaged
        {
            var v=new T[count];
            r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(v.AsSpan()));
            foreach(float f in MemoryMarshal.Cast<T,float>(v))
                Check(f is >=-17 and <=64);
            return v;
        }
        T[] Table<T>(int count) where T:unmanaged
        {
            Check(r.ReadInt32()==count);return Values<T>(count);
        }
        Check(show.Sounds.Length==5 && show.Sounds[0].Start==540 && show.Sounds[1].Start==2444 &&
            show.Sounds[2].Pcm.Length==ThunderClock.LoopFrames*1600 && show.Sounds[3].Pcm.Length==ThunderClock.LoopFrames*1600 &&
            show.Sounds.Skip(2).All(s=>s.Start==0) && show.End==6259 && show.Face.Length==60 &&
            show.Curves.Length==2 && show.Curves[0].Count==271 && show.Curves[1].Count==6260 &&
            show.Models.Length==10 && show.Textures.Length==10 && r.ReadInt32()==Widgets.Length);
        string[] images=["device","companion","silk","atlas","orbit","seal","beam","light","thin","ring"];
        Check(show.Textures.Select(t=>t.Name).SequenceEqual(images));
        for(int i=0;i<Widgets.Length;i++)
        {
            var model=show.Models[i];
            int n=r.ReadInt32(),start=r.ReadInt32(),length=r.ReadInt32();
            Check(model.Name==images[i] && model.Texture==i && n==(i==0?9:i==1?14:49) &&
                  start>0 && start<show.End && length>=2 && length<=show.End-start+1);
            var weights=Values<Vector4>(model.Vertices.Length);
            foreach(var z in weights)
            {
                float sum=0;
                for(int j=0;j<4;j++)
                {
                    float v=z[j];float w=2*(v-(int)v);
                    Check(v>=0 && v<n && w<=1.0001f);sum+=w;
                }
                Check(Math.Abs(sum-1)<.0001f);
            }
            show.Models[i]=model with{Tangents=weights};
            var keys=Values<WidgetKey>(length);
            Check(keys.All(k=>k.Alpha is >=0 and <=1.001f && k.Anchor.LengthSquared()<36 &&
                k.Left.LengthSquared()<9 && k.Right.LengthSquared()<9) && keys[0].Alpha==0 && keys[^1].Alpha==0);
            Widgets[i]=new(start,n,keys,Values<Articulation>(length*n));
        }
        for(int j=3;j<10;j++)Check(show.Models[j].Name=="arc_"+(j-3));
        Spine=Table<Vector4>(128);Branch=Table<Vector2>(96);
        Height=Table<Vector2>(22);Landing=Table<Vector2>(62);
        Rim=Table<float>(82);Right=Table<Vector3>(22);Left=Table<Vector3>(22);
        Beats=Table<Vector2>(27);
        Gate=Table<Vector4>(71*3);
        Check(Gate.All(v=>v.X is >=-.2f and <=.51f && v.Y is >1 and <1.8f && v.Z is >.4f and <.8f && v.W is >=-1.6f and <.1f));
        Check(Beats.All(b=>b.X is >=0 and <9.6f && b.Y is >=0 and <=1.1f) && r.BaseStream.ReadByte()==-1);
    }
}
