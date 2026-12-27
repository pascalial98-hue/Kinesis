// Test-only stand-ins for the two external APIs. The adapter is compiled
// unmodified against them. No Dalamud or game assembly enters this process.
using System.Numerics;
using System.Runtime.InteropServices;
using Kinesis;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using static PropHostChecks;

namespace Dalamud.Plugin.Services
{
    internal sealed class IPluginLog
    {
        public string Last="";
        public void Information(string text)=>Last=text;
    }
}
namespace Dalamud.Plugin
{
    internal sealed record IExposedPlugin(string InternalName,bool IsLoaded);
    internal sealed class IDalamudPluginInterface
    {
        public IExposedPlugin[] InstalledPlugins=[new("Penumbra",true)];
        internal readonly Guid Default=Guid.NewGuid();
        internal Dictionary<string,string>? Paths;
        internal string? Tag;
        internal int Adds,Removals;
        public IDalamudPluginInterface GetIpcSubscriber<A,B>(string name)
        {
            Ensure(name is "Penumbra.GetCollection" or "Penumbra.ResolveDefaultPath","lookup");return this;
        }
        public IDalamudPluginInterface GetIpcSubscriber<A,B,C,D,E,F>(string name)
        {Ensure(name=="Penumbra.AddTemporaryMod.V5","add");return this;}
        public IDalamudPluginInterface GetIpcSubscriber<A,B,C,D>(string name)
        {Ensure(name=="Penumbra.RemoveTemporaryMod.V5","remove");return this;}
        public (Guid Id,string Name)? InvokeFunc(byte value)
        {Ensure(value==224,"default collection");return (Default,"test");}
        public string InvokeFunc(string path)=>Paths?.GetValueOrDefault(path)??path;
        public int InvokeFunc(string tag,Guid id,Dictionary<string,string> files,string meta,int priority)
        {
            Ensure(id==Default && priority==1 && meta=="" && tag.StartsWith("Kinesis.") && Tag==null,"unexpected map");
            Ensure(files.Values.All(File.Exists) && files.Count is 5 or 31,"temporary files");
            Tag=tag;Paths=files;BgObject.Map=files;Adds++;return 0;
        }
        public int InvokeFunc(string tag,Guid id,int priority)
        {
            Ensure(BgObject.Count==0 && id==Default && tag==Tag && priority==1,"release order");
            Tag=null;Paths=BgObject.Map=null;Removals++;return 0;
        }
    }
}

namespace FFXIVClientStructs.FFXIV.Client.Graphics.Scene
{
    internal unsafe struct BgObject
    {
        // A self-contained block with a one-material model and three textures.
        // All pointers are test-owned, stable for the lifetime of this slot.
        public static class Addresses { public static class Create { public static nint Value=1; } }
        public static Dictionary<string,string>? Map;
        public static int Count,FailAt=-1,Created,Destroyed;
        public static readonly string[] Names=new string[16];
        public static readonly nint[] Pointers=new nint[16];
        public Vector3 Position,Scale;
        public Quaternion Rotation;
        public bool IsVisible,IsTransformChanged;
        public float Transparency;
        public int Updates,Culls,Index;
        private bool cleaned;
        public Model* ModelResourceHandle;
        public struct Model { public int LoadState;public void* ModelData;public Mat** MaterialResourceHandles; }
        public struct Mat
        {
            public int LoadState,TextureCount;
            public void* Native;
            public void* Material=>Native;
            public Texture* Textures;
        }
        public struct Texture { public TextureHandle* TextureResourceHandle; }
        public struct TextureHandle { public int LoadState; }
        private Model model;
        private Mat* reference;
        private Mat surface;
        private Texture a,b,c;
        private TextureHandle x,y,z;
        internal static BgObject* At(int i)=>(BgObject*)Pointers[i];
        internal static BgObject* Create(string modelGamePath,string pool)
        {
            Ensure(Map!=null && Map.ContainsKey(modelGamePath) && Count<Names.Length && pool=="","model key");
            if(Count==FailAt)return null;
            var p=(BgObject*)NativeMemory.AllocZeroed((nuint)sizeof(BgObject));
            Pointers[Count]=(nint)p;Names[Count]=modelGamePath;p->Index=Count++;Created++;
            p->IsVisible=true;
            p->ModelResourceHandle=&p->model;
            p->model.LoadState=7;p->model.ModelData=p;
            p->model.MaterialResourceHandles=&p->reference;
            p->reference=&p->surface;p->surface.LoadState=7;p->surface.Native=p;
            p->surface.TextureCount=3;p->surface.Textures=&p->a;
            p->a.TextureResourceHandle=&p->x;p->b.TextureResourceHandle=&p->y;p->c.TextureResourceHandle=&p->z;
            p->x.LoadState=p->y.LoadState=p->z.LoadState=7;
            return p;
        }
        public void SetTransparency(float x){Ensure(x is >=0 and <=1,"alpha range");Transparency=x;}
        public void UpdateCulling(){Ensure(IsVisible && !cleaned,"hidden culling");Culls++;}
        public void UpdateTransforms(bool children)
        {Ensure(!children && IsVisible && !cleaned && Culls==Updates+1,"hidden transform");Updates++;}
        public void CleanupRender(){Ensure(!IsVisible && !cleaned && Map!=null,"cleanup");cleaned=true;}
        public void Dtor(byte flag)
        {
            Ensure(cleaned && flag==1 && Index==Count-1 && Map!=null,"incorrect destroy");
            var p=Pointers[--Count];Pointers[Count]=0;Destroyed++;
            NativeMemory.Free((void*)p);
        }
    }
}

internal static unsafe class PropHostChecks
{
    private static string? failure;
    internal static void Ensure(bool good,string message)
    {
        if(good)return;
        failure??=message;
        throw new InvalidOperationException("prop host: "+message);
    }
    private static void CheckFrame(PropBatch batch)
    {
        Ensure(BgObject.Count==batch.Poses.Length,"count");
        for(int i=0;i<BgObject.Count;i++)
        {
            var p=BgObject.At(i);var a=batch.Poses[i];
            Ensure(BgObject.Names[i]==batch.Models[i] && p->IsVisible==(a.Opacity>0),"wrong visible model");
            if(!p->IsVisible)continue;
            Ensure(p->Position==a.Position && p->Scale==a.Scale && p->Rotation==a.Rotation &&
                Math.Abs(p->Transparency-(1-a.Opacity))<1e-6f && p->Updates>0,"placement");
        }
    }
    private static Dictionary<string,string> Cache(PropHost host)
    {
        Dictionary<string,string>? files=null;
        Ensure(SpinWait.SpinUntil(()=>(files=host.Prepare())!=null,TimeSpan.FromSeconds(15)),"cache preparation");
        return files!;
    }
    internal static void Test(Performance show,Performance other,string folder)
    {
        var pi=new IDalamudPluginInterface();
        var log=new IPluginLog();
        var host=new PropHost(pi,log,show);
        var session=new PropSession(host,show);
        var files=Cache(host);
        var scratch=Path.GetDirectoryName(files.Values.First())!;
        var plan=PropBatch.Windows(show);var scene=new Scene(show);
        using var report=new StreamWriter(Path.Combine(folder,"prop-pool.tsv"));
        report.WriteLine("case\tcreated\tdestroyed\tadded\tremoved");
        StagePose Key(float frame,bool photo=false)=>new(new(Node.Story,10,1,frame),Matrix4x4.Identity,new(4),new(4),1,Photo:photo);
        void Balanced(string label)
        {
            Ensure(failure==null && BgObject.Count==0 && BgObject.Created==BgObject.Destroyed &&
                pi.Tag==null && pi.Paths==null && pi.Adds==pi.Removals,"balance "+failure);
            report.WriteLine($"{label}\t{BgObject.Created}\t{BgObject.Destroyed}\t{pi.Adds}\t{pi.Removals}");
        }
        try
        {
            var shot=Key(5141);
            pi.InstalledPlugins=[];session.Tick(shot,0);
            Ensure(!session.Owns(shot) && pi.Adds==0 && BgObject.Count==0,"provider absent");
            session.Stop();pi.InstalledPlugins=[new("Penumbra",true)];Balanced("absent");
            for(int k=0;k<13;k++)
            {
                BgObject.FailAt=k;
                session.Tick(shot,1);
                Ensure(!session.Owns(shot) && BgObject.Count==0 && pi.Tag==null,"partial create on "+k);
                session.Stop();Balanced("fault-"+k);
            }
            BgObject.FailAt=-1;
            foreach(bool photo in new[]{false,true})
            foreach(var batch in plan)
            {
                for(int j=batch.Start*2;j<batch.End*2;j++)
                {
                    var pose=Key(j*.5f,photo);
                    int previous=BgObject.Count;
                    session.Tick(pose,j*1000L/120);
                    Ensure(BgObject.Count-previous<=2,"preload burst");
                    if(BgObject.Count<batch.Poses.Length)
                    {
                        Ensure(!session.Owns(pose) && j<batch.Start*2+7,"staging");
                        for(int k=0;k<BgObject.Count;k++)Ensure(!BgObject.At(k)->IsVisible,"premature display");
                        continue;
                    }
                    Ensure(session.Owns(pose) && batch.Sample(scene,pose,-1),"not ready");
                    CheckFrame(batch);
                }
                session.Tick(Key(batch.End,photo),0);
                Balanced($"play-{photo}-{batch.Start}");
            }
            session.Tick(Key(4725),1);Ensure(BgObject.Count==2 && !session.Owns(Key(4725)),"preload");
            session.Stop();Balanced("interrupt-loading");
            session.Tick(shot,1);CheckFrameAfterReady();
            var last=BgObject.At(12)->ModelResourceHandle;
            last->MaterialResourceHandles[0]->Textures[2].TextureResourceHandle->LoadState=2;
            session.Tick(shot,20);
            Ensure(!session.Owns(shot),"lost state not released");Balanced("lost-texture");
            session.Stop();session.Tick(shot,21);CheckFrameAfterReady();
            BgObject.At(2)->ModelResourceHandle->MaterialResourceHandles[0]->TextureCount=2;
            session.Tick(shot,38);
            Ensure(!session.Owns(shot),"broken material");Balanced("lost-material");
            session.Stop();session.Tick(shot,50);CheckFrameAfterReady();
            session.Stop();session.Stop();Balanced("unload");
            void CheckFrameAfterReady()=>Ensure(session.Owns(shot) && BgObject.Count==13,"play after error");
        }
        finally{session.Stop();host.Dispose();}
        Ensure(!Directory.Exists(scratch),"prop cache retained");
        using(var staff=new PropHost(pi,log,other))
        {
            var staffMap=Cache(staff);var b=new PropBatch();
            b.Poses[0]=new(new(.4f,1.3f,2.1f),Quaternion.Identity,Vector3.One,.45f);
            Ensure(staff.Register(pi.Default,staffMap) && staff.Spawn(b) && staff.Place(b)==PropLoad.Ready,"staff adapter");
            CheckFrame(b);
            var item=BgObject.At(0);
            Ensure(item->IsTransformChanged && item->Updates==1,"initial transform");
            item->IsTransformChanged=false;
            var next=new PropMount(new(.54f,1.28f,2.2f),Quaternion.CreateFromAxisAngle(Vector3.UnitY,.31f),new(.94f),.8f);
            Ensure(!staff.FollowStaff(new PropBatch(),next) && staff.FollowStaff(b,next),"staff owner");
            Ensure(item->Position==next.Position && item->Rotation==next.Rotation && item->Scale==next.Scale &&
                item->IsTransformChanged && item->Updates==2 && item->Culls==2 &&
                MathF.Abs(item->Transparency-.55f)<1e-6f,"late transform only");
            b.Poses[0]=next;
            Ensure(staff.Place(b)==PropLoad.Ready && item->Updates==2,"duplicate placement after animation");
            CheckFrame(b);
            b.Poses[0]=next with {Position=Vector3.Zero};
            Ensure(staff.Place(b)==PropLoad.Ready && item->Updates==3,"normal placement resumes");
            CheckFrame(b);staff.Destroy();Ensure(!staff.FollowStaff(b,next),"released staff");
            Ensure(staff.Remove(pi.Default),"staff unregister");Balanced("staff");
        }
        Console.WriteLine($"OK prop adapter: {BgObject.Created} created and destroyed, {pi.Adds} leases returned, 13 partial creations, two complete live/photo simulations.");
    }
}
