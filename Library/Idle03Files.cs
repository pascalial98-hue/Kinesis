using System.IO.Compression;
using System.Security.Cryptography;

namespace Kinesis;

// Lengths are the last 60 Hz sample, not the number of samples. PAP timelines
// use 30 Hz ticks, so an odd endpoint is held for exactly one extra sample.
internal sealed record Idle03Pack(MotionKit Kit,int Intro,int Story,int Files,string Code)
{
    private static readonly Idle03Pack[] Packs=[
        new(Catalog.First,128,6510,63,""),
        new(Catalog.Gilberta,105,3758,4,"gi"),
        new(Catalog.Zhuang,270,6259,16,"zf"),
        new(Catalog.Rossi,160,3100,16,"ro")
    ];
    internal static Idle03Pack For(MotionKit kit)
    {
        foreach(var item in Packs)if(ReferenceEquals(item.Kit,kit))return item;
        throw new ArgumentOutOfRangeException(nameof(kit));
    }
    internal float LocalSeconds(bool loop)=>(loop?Story:Intro)/60f;
    internal float PapSeconds(bool loop)=>(((loop?Story:Intro)+1)&~1)/60f;
    internal static bool Known(bool loop,float seconds)
    {
        foreach(var item in Packs)if(MathF.Abs(seconds-item.PapSeconds(loop))<.004f)return true;
        return false;
    }
    internal bool Owns(string path,string ext)
    {
        if(path is Idle03Files.Start or Idle03Files.Loop)return true;
        string id=Code.Length==0?"":"ki_"+Code+"_";
        return ext switch
        {
            ".pap"=>path.StartsWith("chara/human/c0801/animation/f0002/nonresident/"+
                (Code.Length==0?"sp27paw_":"ki03_"+Code+"_"),StringComparison.Ordinal),
            ".avfx"=>path.StartsWith("vfx/common/eff/sp03_"+id,StringComparison.Ordinal),
            ".atex"=>path.StartsWith("vfx/common/texture/sp03_"+id,StringComparison.Ordinal),
            ".scd"=>path.StartsWith("sound/vfx/swp61paw/"+id,StringComparison.Ordinal),
            _=>false
        };
    }
}

// Files persist through a delayed LL read. Only the Penumbra redirection has
// a lease. No active mod mappings, remote filenames or paths supplied by UI.
internal static class Idle03Files
{
    internal const string Folder="Kinesis - Kelubi 03 Assets";
    internal const string Start="chara/human/c0801/animation/a0001/bt_common/emote/pose03_start.pap";
    internal const string Loop="chara/human/c0801/animation/a0001/bt_common/emote/pose03_loop.pap";
    private const string Metadata="""
        {"FileVersion":4,"Identifier":"915beb0b-9bb7-4420-b42f-69003194044d","Name":"Kinesis · 小刻 03 同步资源","LastWrite":"2026-12-30T00:00:00Z","Author":"Kinesis","Version":"0.6.2","Description":"仅存放同步资源。由 Kinesis 的 Lightless待机动作同步（实验）开关管理，无需启用。","ModTags":[],"Groups":[],"DefaultData":{"Files":{},"FileSwaps":{},"Manipulations":[]}}
        """;
    private static void Plain(string path)
    {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("Share folder contains a redirected path.");
    }
    private static void Store(string path,byte[] bytes,byte[] digest)
    {
        if(!File.Exists(path))
        {
            // A failed write cannot replace a working asset or an unrelated file.
            string staging=path+"."+Guid.NewGuid().ToString("N")+".partial";
            using(var stream=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                stream.Write(bytes);
            File.Move(staging,path,false);
        }
        Plain(path);
        using var saved=File.OpenRead(path);
        if(saved.Length!=bytes.Length || !SHA256.HashData(saved).AsSpan().SequenceEqual(digest))
            throw new IOException("Unexpected content in Kinesis idle folder.");
    }

    // c0301 has no private 05/06 pair. Do not remap another body's shared fallback.
    internal static bool Supported(int slot,int body=Midlander.Reference)=>
        Midlander.Supports(body) && slot is >=1 and <=6 && (body!=301 || slot<=4);
    internal static string ForSlot(string path,int slot,int body=Midlander.Reference)
    {
        if(!Supported(slot,body))throw new ArgumentOutOfRangeException(nameof(slot));
        if(path is Start or Loop)path=path.Replace("pose03_", $"pose0{slot}_",StringComparison.Ordinal);
        return body==Midlander.Reference?path:path.Replace("/c0801/",$"/c{body:D4}/",StringComparison.Ordinal);
    }

    // Only rename the primary entry and its own C009, never the Havok data.
    private static void BindStanding(byte[] data,bool loop,int slot,int body)
    {
        bool ears=body==701 && slot==3 && !loop;
        int header=ears?106:66;
        ReadOnlySpan<byte> clip=loop?"cbem_pose03_2lp\0"u8:"cbem_pose03_1\0"u8;
        if(data.Length<header+8 || !data.AsSpan(0,4).SequenceEqual("pap "u8) ||
           BitConverter.ToUInt16(data,8)!=(ears?2:1) || BitConverter.ToUInt16(data,10)!=body ||
           BitConverter.ToInt32(data,14)!=26 || BitConverter.ToInt32(data,18)!=header ||
           ears && !data.AsSpan(66).StartsWith("cbep_e_pose03_1\0"u8) ||
           !data.AsSpan(26).StartsWith(clip))
            throw new InvalidDataException("Unexpected standing entry.");
        int t=BitConverter.ToInt32(data,22);
        if(t<=header || t>data.Length-8 || !data.AsSpan(t).StartsWith("TMLB"u8))
            throw new InvalidDataException("Unexpected standing timeline.");
        int size=BitConverter.ToInt32(data,t+4);
        if(size<12 || size>data.Length-t || !ears && size!=data.Length-t)
            throw new InvalidDataException("Unexpected standing length.");
        if(ears)
        {
            int second=t+((size+3)&~3);
            if(second>data.Length-12 || !data.AsSpan(second).StartsWith("TMLB"u8) ||
               BitConverter.ToInt32(data,second+4)!=data.Length-second)
                throw new InvalidDataException("Missing ear timeline.");
        }
        var events=data.AsSpan(t,size);
        int name=events.IndexOf(clip);
        if(name<8 || name!=events.LastIndexOf(clip))
            throw new InvalidDataException("Ambiguous standing name.");
        data[26+10]=events[name+10]=(byte)('0'+slot);
    }

    internal static Dictionary<string,string> Prepare(string root,byte slot=3,MotionKit? kit=null,int body=Midlander.Reference)
    {
        var pack=Idle03Pack.For(kit??Catalog.First);
        if(!Supported(slot,body))throw new ArgumentOutOfRangeException(nameof(slot));
        if(!Path.IsPathFullyQualified(root) || !Directory.Exists(root) || Path.GetPathRoot(root)==root)
            throw new DirectoryNotFoundException("Penumbra root unavailable.");
        string dir=Path.Combine(root,Folder);
        string manifest=Path.Combine(dir,"meta.json");
        if(Directory.Exists(dir))
        {
            Plain(dir);
            if(!File.Exists(manifest))throw new IOException("Share folder already in use.");
            Plain(manifest);
            using var file=File.OpenRead(manifest);
            if(file.Length>32768)throw new IOException("Share manifest size.");
            using var doc=System.Text.Json.JsonDocument.Parse(file);
            var value=doc.RootElement;
            if(value.GetProperty("Identifier").GetString()!="915beb0b-9bb7-4420-b42f-69003194044d" ||
                value.GetProperty("DefaultData").GetProperty("Files").EnumerateObject().Any() ||
                value.GetProperty("Groups").GetArrayLength()!=0)
                throw new IOException("Share folder not owned by Kinesis.");
        }
        else
        {
            Directory.CreateDirectory(dir);
            Plain(dir);
            var meta=System.Text.Encoding.UTF8.GetBytes(Metadata);
            Store(manifest,meta,SHA256.HashData(meta));
        }
        using var stream=AssetPack.Open($"Share.{pack.Kit.Prefix}03.gz");
        using var r=new BinaryReader(stream);
        if(!r.ReadBytes(4).AsSpan().SequenceEqual("KP03"u8) || r.ReadInt32()!=pack.Files)
            throw new InvalidDataException("Idle share header.");
        var targets=body==Midlander.Reference?null:new IdleStandingTargets(pack,body,slot);
        int count=pack.Files+2*((targets?.Faces??1)-1);
        var files=new Dictionary<string,string>(count,StringComparer.OrdinalIgnoreCase);
        void Save(string game,byte[] data,byte[] digest)
        {
            if(game is Start or Loop)
            {
                BindStanding(data,game==Loop,slot,body);
                digest=SHA256.HashData(data);
            }
            string path=Path.Combine(dir,Convert.ToHexString(digest)+Path.GetExtension(game));
            Store(path,data,digest);
            files.Add(ForSlot(game,slot,body),path);
        }
        for(int i=0;i<pack.Files;i++)
        {
            string game=System.Text.Encoding.ASCII.GetString(r.ReadBytes(r.ReadByte()));
            string ext=Path.GetExtension(game);
            int length=r.ReadInt32();
            if(length is <=0 or >16000000 || game.Contains("..") || game.Contains('\\') ||
               !pack.Owns(game,ext))
                throw new InvalidDataException("Invalid idle share path.");
            var digest=r.ReadBytes(32);
            var data=r.ReadBytes(length);
            if(data.Length!=length || !SHA256.HashData(data).AsSpan().SequenceEqual(digest))
                throw new InvalidDataException("Idle share digest.");
            if(targets==null)Save(game,data,digest);
            else targets.Emit(game,data,digest,Save);
        }
        targets?.Verify();
        if(files.Count!=count || !files.ContainsKey(ForSlot(Start,slot,body)) ||
           !files.ContainsKey(ForSlot(Loop,slot,body)) || stream.ReadByte()!=-1)
            throw new InvalidDataException("Incomplete idle share.");
        return files;
    }
}
