using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace Kinesis;

// All times here are offsets into one 60 Hz timeline. Audio uses source
// PCM samples, never a looping game sound event or a handle to another mod.
internal readonly record struct PerformanceTime(Node Node,int Serial,int Cycle,float Frame)
{
    internal bool Valid=>Node is Node.PawIntro or Node.Story && Frame>=0 && float.IsFinite(Frame);
    internal bool Loop=>Node==Node.Story;
    internal static PerformanceTime At(in AnimationFrame a) =>
        a.State.Node is Node.PawIntro or Node.Story
            ?new(a.State.Node,a.State.Serial,a.Cycle,a.Tree.Action.Seconds*60):default;
}

internal readonly record struct PortraitKey(Vector3 P,Quaternion Q);
internal readonly record struct PortraitSection(bool Story,int Start,int Count,PortraitKey[] Keys);
internal sealed record AudioCue(int Start,byte[] Pcm);
internal sealed record Skin(string Name,int Width,int Height,int Channels,byte[] Pixels);
internal readonly record struct MeshVertex(Vector3 Position,Vector3 Normal,Vector2 Uv);
internal sealed record Geometry(string Name,int Texture,MeshVertex[] Vertices,ushort[] Indices);
internal readonly record struct PropKey(Vector3 P,Quaternion Q,Vector3 Scale,float Alpha,Vector3 Left,Vector3 Right);
internal sealed record Prop(int Mesh,int Start,PropKey[] Keys);
internal readonly record struct BillboardKey(Vector3 P,float Angle,float Alpha,float Size);
internal sealed record Mark(int Texture,int Start,Vector3 Tint,BillboardKey[] Keys);

internal sealed class Performance
{
    internal readonly (string Name,string Parent)[] Face;
    internal readonly PortraitSection[] Curves;
    internal readonly AudioCue[] Sounds;
    internal readonly Skin[] Textures;
    internal readonly Geometry[] Models;
    internal readonly Prop[] Actors;
    internal readonly Mark[] Marks;
    internal readonly int MaximumDraws;
    internal readonly int End;
    internal Performance(MotionBank bank)
    {
        End=bank.Theatre.Story.Frames-1;
        using var raw=bank.Kit.Open("Performance.gz");
        using var stream=new GZipStream(raw,CompressionMode.Decompress);
        using var r=new BinaryReader(stream,Encoding.UTF8);
        int Number(int low=1,int high=1024)
        {
            int n=r.ReadInt32();
            return n>=low && n<=high?n:throw new InvalidDataException($"Stage value {n}");
        }
        string Token()
        {
            var n=r.ReadString();
            return n.Length is >0 and <64 && n.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_')?
                n:throw new InvalidDataException("Invalid asset token");
        }
        static void Check(bool ok)
        {
            if(!ok)throw new InvalidDataException("Invalid performance asset");
        }
        T[] Block<T>(int length) where T:unmanaged
        {
            T[] a=new T[length];
            stream.ReadExactly(MemoryMarshal.AsBytes(a.AsSpan()));
            return a;
        }
        T[] ArrayOf<T>(int max,Func<T> read)
        {
            var all=new T[Number(1,max)];
            for(int i=0;i<all.Length;i++)all[i]=read();
            return all;
        }
        Check(r.ReadUInt32()==0x3130534b);
        Face=ArrayOf(128,()=>(Token(),Token()));
        Check(Face.All(b=>b.Name.StartsWith("j_f_",StringComparison.Ordinal)) &&
              Face.Select(b=>b.Name).Distinct().Count()==Face.Length);
        Curves=ArrayOf(32,()=>{
            bool loop=r.ReadBoolean();
            int start=Number(0,End),count=Number(2,End+1);
            Check(start+count<=(loop?End+1:bank.Theatre.Intro.Frames));
            var keys=Block<PortraitKey>(checked(count*Face.Length));
            Check(keys.All(k=>k.P.LengthSquared()<.001f && k.Q.LengthSquared() is >.999f and <1.001f));
            return new PortraitSection(loop,start,count,keys);
        });
        Sounds=ArrayOf(32,()=>{
            int start=Number(0,End-1);
            var pcm=Block<byte>(Number(2,8_000_000));
            Check(pcm.Length%2==0 && start+pcm.Length/1600f<=End);
            return new AudioCue(start,pcm);
        });
        Textures=ArrayOf(128,()=>{
            string n=Token();int w=Number(1,4096),h=Number(1,4096),c=r.ReadByte();
            Check(c==4 || c==1);
            return new Skin(n,w,h,c,Block<byte>(checked(w*h*c)));
        });
        int Texture()=>Number(0,Textures.Length-1);
        Models=ArrayOf(128,()=>{
            string n=Token();int t=Texture(),vc=Number(3,65535),ic=Number(3,1_000_000);
            var v=Block<MeshVertex>(vc);
            var i=Block<ushort>(ic);
            Check(ic%3==0 && i.All(x=>x<vc) && v.All(x=>x.Position.LengthSquared()<25 &&
                x.Normal.LengthSquared() is >.98f and <1.02f && x.Uv.X is >=0 and <=1 && x.Uv.Y is >=0 and <=1));
            return new Geometry(n,t,v,i);
        });
        Actors=ArrayOf(64,()=>{
            int mesh=Number(0,Models.Length-1),start=Number(0,End);
            var keys=Block<PropKey>(Number(2,End+1-start));
            Check(keys.All(p=>p.P.LengthSquared()<400 && p.Left.LengthSquared()<64 && p.Right.LengthSquared()<64 &&
                p.Scale.LengthSquared()<80 && p.Alpha is >=0 and <=1.001f && p.Q.LengthSquared() is >.999f and <1.001f));
            return new Prop(mesh,start,keys);
        });
        Marks=ArrayOf(512,()=>{
            int tex=Texture(),start=Number(0,End),count=Number(2,(End-start)/2+1);
            var tint=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
            var keys=Block<BillboardKey>(count);
            Check(tint.LengthSquared()<100 && keys.All(m=>m.P.LengthSquared()<256 && float.IsFinite(m.Angle)
                && m.Size is >=0 and <12 && m.Alpha is >=0 and <10));
            return new Mark(tex,start,tint,keys);
        });
        Check(stream.ReadByte()==-1);
        MaximumDraws=Actors.Length*2+Marks.Length;
    }

    internal bool SampleFace(PerformanceTime t,Span<PortraitKey> output)
    {
        if(!t.Valid || output.Length<Face.Length)return false;
        foreach(var s in Curves)
        {
            float f=t.Frame-s.Start;
            if(s.Story!=t.Loop || f<=0 || f>=s.Count-1)continue;
            int a=(int)f,b=a*Face.Length;
            float w=f-a;
            for(int j=0;j<Face.Length;j++)
            {
                var x=s.Keys[b+j];var y=s.Keys[b+j+Face.Length];
                output[j]=new(Vector3.Lerp(x.P,y.P,w),Quaternion.Slerp(x.Q,y.Q,w));
            }
            return true;
        }
        return false;
    }
}

// An observed pose is the sole clock. The serial identifies a new session,
// the cycle identifies the wrap within that session. A hitch may skip samples
// but must never burst stale one-shots or play an event twice on one frame.
internal sealed class CuePlayer(Performance show)
{
    private PerformanceTime prior;
    private int playing=-1;
    internal void Reset(){prior=default;Suspend();}
    // The device may have stopped even when the animation clock stood still.
    internal void Suspend()=>playing=-1;
    internal readonly record struct Pulse(int Sound,int SkipBytes,bool Stop,bool Resumed=false,int Muted=-1);
    internal Pulse Read(PerformanceTime t,bool ready=true)
    {
        bool changed=prior.Valid && (!t.Valid || prior.Serial!=t.Serial || prior.Cycle!=t.Cycle || prior.Node!=t.Node);
        if(!t.Valid){Reset();return new(-1,0,changed);}
        float last=prior.Valid && !changed?prior.Frame:-1;
        if(t.Frame<last)t=prior;
        prior=t;
        if(changed)Suspend();
        // A gate can open in the middle of a cue, after a start that was
        // silent, or on the very same pose. Seek to that sample, once.
        if(t.Loop)for(int j=show.Sounds.Length-1;j>=0;j--)
        {
            var cue=show.Sounds[j];
            if(t.Frame<cue.Start)continue;
            float elapsed=t.Frame-cue.Start;
            if(elapsed>=cue.Pcm.Length/1600f)continue;
            int offset=(int)(elapsed*800)*2; // 48 kHz, mono PCM16, 60 animation frames/s
            if(offset>=cue.Pcm.Length-4)continue;
            if(!ready)
            {
                bool stop=playing!=-1;
                Suspend();
                return new(-1,0,changed||stop,Muted:last<cue.Start?j:-1);
            }
            if(playing==j)return new(-1,0,false);
            playing=j;
            return new(j,offset,changed,Resumed:last>=cue.Start || elapsed>=10);
        }
        bool ended=playing!=-1;
        Suspend();
        return new(-1,0,changed||ended);
    }
}
