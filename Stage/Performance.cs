using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace Kinesis;

// All times here are offsets into one 60 Hz timeline. Audio uses source
// PCM samples, never a looping game sound event or a handle to another mod.
internal readonly record struct PerformanceTime(Node Node,int Serial,int Cycle,float Frame,AerialFrame Aerial=default)
{
    internal bool Valid=>(Aerial.Active || Node is Node.PawIntro or Node.Story) && Frame>=0 && float.IsFinite(Frame);
    internal bool Loop=>!Aerial.Active && Node==Node.Story;
    internal bool VisibleScene=>Valid && (Loop || Aerial.Active && Aerial.Opacity>.002f);
    internal bool Matches(in AnimationFrame a)=>Valid && (Aerial.Active?
        a.Aerial.Active && Aerial.IsThunder==a.Aerial.IsThunder && Aerial.Serial==a.Aerial.Serial:
        !a.Aerial.Active && Serial==a.State.Serial && Node==a.State.Node);
    internal static PerformanceTime At(in AnimationFrame a)
    {
        // The external 03 timeline owns all facial, prop, sound and VFX cues.
        // Only its body cursor flows into the local pose mixer.
        if(a.Input.Binding.Paw)return default;
        if(a.Aerial.Active)
        {
            if(a.Aerial.IsThunder)
            {
                var v=a.Aerial;
                int wrap=(int)Math.Floor(v.Age*60d/ThunderClock.LoopFrames);
                return new(Node.Stride,v.Serial,v.Exiting?int.MaxValue:wrap+1,
                    v.Exiting?v.Release*60:(float)(v.Age*60d-wrap*ThunderClock.LoopFrames),v);
            }
            // The flying sound bed has a separate, longer period than the
            // gliding pose. An underlying stride change never restarts it.
            float frames=a.Aerial.Age*60;
            int pass=(int)Math.Max(0,(frames-8)/416);
            return new(Node.Stride,a.Aerial.Serial,pass+1,frames-pass*416,a.Aerial);
        }
        return a.State.Node is Node.PawIntro or Node.Story
            ?new(a.State.Node,a.State.Serial,a.Cycle,a.Tree.Action.Seconds*60):default;
    }
}

internal readonly record struct PortraitKey(Vector3 P,Quaternion Q);
internal readonly record struct PortraitSection(bool Story,int Start,int Count,PortraitKey[] Keys);
internal sealed record AudioCue(int Start,byte[] Pcm);
// KM albedo and billboards use one raw level. The staff carries its full
// original 2K BC chains (including the single-block levels below 4x4).
internal enum Blocks : byte { Raw, Normal=5, Linear=7, Srgb=8, Discharge=9 }
internal sealed record Skin(string Name,int Width,int Height,int Channels,byte[] Pixels,Blocks Format=Blocks.Raw)
{
    internal int Levels=>Format switch {Blocks.Raw=>1,Blocks.Discharge=>6,_=>12};
    private bool Packed=>Format is Blocks.Srgb or Blocks.Normal or Blocks.Linear;
    internal int Pitch(int level)=>!Packed?(Width>>level)*Channels:16*Math.Max(1,(Width>>level)/4);
    internal int Bytes(int level)=>Pitch(level)*(!Packed?Height>>level:Math.Max(1,(Height>>level)/4));
}
internal readonly record struct MeshVertex(Vector3 Position,Vector3 Normal,Vector2 Uv);
internal sealed record Geometry(string Name,int Texture,MeshVertex[] Vertices,ushort[] Indices,Vector4[]? Tangents=null);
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
    internal readonly KelubiGrip? Knife;
    internal readonly RossiDagger? Dagger;
    internal readonly Mark[] Marks;
    internal readonly int MaximumDraws;
    internal readonly int End;
    internal readonly bool HasStaff,HasThunder;
    internal bool Layered=>HasStaff || HasThunder;
    internal readonly ZhuangArchive? Thunder;
    internal Performance(MotionBank bank)
    {
        Knife=bank.Knife;
        End=bank.Theatre.Story.Frames-1;
        using var stream=bank.Kit.Open("Performance.gz");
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
        HasStaff=bank.Staff!=null;HasThunder=bank.Thunder!=null;
        bool dagger=bank.Kit.Rossi;
        Check(r.ReadUInt32()==(dagger?0x3630534bu:HasStaff?0x3330534bu:HasThunder?0x3530534bu:0x3130534bu));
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
            if(HasStaff && c is 5 or 7 or 8)
            {
                Check(w==2048 && h==2048);
                var skin=new Skin(n,w,h,c==5?2:4,[],(Blocks)c);
                int bytes=0;
                for(int i=0;i<skin.Levels;i++)bytes+=skin.Bytes(i);
                return skin with{Pixels=Block<byte>(bytes)};
            }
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
            var tangents=HasStaff?Block<Vector4>(vc):null;
            if(tangents!=null)Check(tangents.All(b=>Math.Abs(b.W)==1 && b.LengthSquared() is >1.99f and <2.01f));
            return new Geometry(n,t,v,i,tangents);
        });
        if(HasStaff)
        {
            Check(Sounds.Length==1 && Sounds[0].Start==8 && Sounds[0].Pcm.Length==416*1600 &&
                Models.Length==1 && Models[0].Name=="ferula" && Models[0].Texture==0 &&
                Textures.Length==7 && Textures[0] is {Name:"ferula",Format:Blocks.Srgb} &&
                Textures[1] is {Name:"normal",Format:Blocks.Normal} &&
                Textures[2] is {Name:"finish",Format:Blocks.Linear} &&
                Textures[3] is {Name:"emission",Format:Blocks.Srgb} &&
                Textures[4] is {Name:"spark",Channels:1} && Textures[5] is {Name:"flow",Channels:1} &&
                Textures[6] is {Name:"wisp",Channels:1} &&
                Curves.Length==2 && !Curves[0].Story && Curves[1].Story &&
                Curves[0].Count==bank.Theatre.Intro.Frames && Curves[1].Count==End+1 &&
                stream.ReadByte()==-1);
            Actors=[];Marks=[];MaximumDraws=StaffLight.Capacity;
            return;
        }
        if(HasThunder)
        {
            Thunder=new(this,r);
            // Only this kit needs the launch, wake and landing masks.
            // Keep the original show archive (including all cues) intact.
            Check(Textures.Length==StormLight.Sheet);
            using var mask=bank.Kit.Open("Discharge.gz");
            var sheet=new Skin("discharge",2048,2560,1,[],Blocks.Discharge);
            int total=0;
            for(int level=0;level<sheet.Levels;level++)total+=sheet.Bytes(level);
            var alpha=new byte[total];
            mask.ReadExactly(alpha);
            Check(mask.ReadByte()==-1);
            Textures=[..Textures,sheet with {Pixels=alpha}];
            Actors=[];Marks=[];MaximumDraws=StormLight.Capacity;return;
        }
        Actors=ArrayOf(64,()=>{
            int mesh=Number(0,Models.Length-1),start=Number(0,End);
            var keys=Block<PropKey>(Number(2,End+1-start));
            Check(keys.All(p=>p.P.LengthSquared()<400 && p.Left.LengthSquared()<64 && p.Right.LengthSquared()<64 &&
                p.Scale.LengthSquared()<80 && p.Alpha is >=0 and <=1.001f && p.Q.LengthSquared() is >.999f and <1.001f));
            // All tracks use the same reference wrists for frame prediction.
            if(Knife is {} knife)
                for(int i=Math.Max(0,KelubiGrip.First-start);i<keys.Length && i+start<KelubiGrip.Free;i++)
                    keys[i]=keys[i] with {Right=keys[i].Right+knife.Shift(start+i)};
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
        if(dagger)
        {
            Check(Actors.Length==1 && Actors[0].Mesh==0 && Models.Length==1 && Models[0].Name=="dagger" &&
                Textures.Length==3 && Models[0].Texture==0 && Sounds.Length==2 &&
                Curves.Length==2 && !Curves[0].Story && Curves[1].Story &&
                Curves[0].Count==bank.Theatre.Intro.Frames && Curves[1].Count==End+1 &&
                Marks.Length==6 && Marks.All(m=>m.Texture>0 && m.Start>=Actors[0].Start &&
                    m.Start+2*(m.Keys.Length-1)<=Actors[0].Start+Actors[0].Keys.Length-1));
            Dagger=new RossiDagger(bank,Actors[0]);
        }
        MaximumDraws=Actors.Length*2+Marks.Length;
    }

    // Rossi's 60 Hz story has three long, identical holds around the two acts.
    // During those holds leave the whole partial to the game (including blink).
    // Blend on the constant keys, keeping the authored acting at full strength.
    private static float RossiFaceWeight(PerformanceTime t)
    {
        static float Ramp(float frames)
        {
            float u=Math.Clamp(frames/24f,0f,1f);
            return u*u*(3-2*u);
        }
        float f=t.Frame;
        if(!t.Loop)return Ramp(160-f);
        return Math.Max(Ramp(Math.Min(f-456,1254-f)),Ramp(Math.Min(f-1686,2324-f)));
    }
    internal bool SampleFace(PerformanceTime t,Span<PortraitKey> output)
    {
        if(!t.Valid || t.Aerial.Active || output.Length<Face.Length)return false;
        float weight=Dagger==null?1:RossiFaceWeight(t);
        if(weight<=0)return false;
        foreach(var s in Curves)
        {
            float f=t.Frame-s.Start;
            // The relaxed expression includes the endpoints of both clips.
            if(s.Story!=t.Loop || (HasStaff||HasThunder||Dagger!=null?f<0 || f>s.Count-1:f<=0 || f>=s.Count-1))continue;
            int a=Math.Min((int)f,s.Count-2),b=a*Face.Length;
            float w=f-a;
            for(int j=0;j<Face.Length;j++)
            {
                var x=s.Keys[b+j];var y=s.Keys[b+j+Face.Length];
                Vector3 p=Vector3.Lerp(x.P,y.P,w);
                Quaternion q=Quaternion.Slerp(x.Q,y.Q,w);
                output[j]=weight==1?new(p,q):new(p*weight,Quaternion.Slerp(Quaternion.Identity,q,weight));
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
        bool changed=prior.Valid && (!t.Valid || prior.Serial!=t.Serial || prior.Cycle!=t.Cycle || prior.Node!=t.Node || prior.Aerial.Active!=t.Aerial.Active);
        if(!t.Valid){Reset();return new(-1,0,changed);}
        // The source voice already owns both the first pass and an
        // immediately queued looping bed. A foreground return deliberately
        // re-seeks, while a cycle boundary alone must not recreate the voice.
        if(show.HasThunder && ready && playing is 2 or 3 && t.Aerial.IsThunder && !t.Aerial.Exiting &&
           prior.Aerial.IsThunder && !prior.Aerial.Exiting && t.Serial==prior.Serial && t.Cycle>=prior.Cycle)
        {
            prior=t;
            return new(-1,0,false);
        }
        float last=prior.Valid && !changed?prior.Frame:-1;
        if(t.Frame<last)t=prior;
        prior=t;
        if(changed)Suspend();
        // A gate can open in the middle of a cue, after a start that was
        // silent, or on the very same pose. Seek to that sample, once.
        int first=0,lastCue=show.Sounds.Length-1;
        if(show.HasThunder)
        {
            if(t.Aerial.IsThunder)first=lastCue=t.Aerial.Exiting?4:t.Cycle==1?2:3;
            else lastCue=1;
        }
        if(show.HasStaff?t.Aerial.Active && t.Aerial.Volume>0:t.Loop || t.Aerial.IsThunder)
        for(int j=lastCue;j>=first;j--)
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
