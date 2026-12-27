using System.Numerics;
using System.IO.Compression;
using System.Reflection;

namespace Kinesis;

internal sealed class PawLibrary
{
    internal readonly Clip Short,Intro,Story;

    internal PawLibrary(MotionKit kit,int stride)
    {
        using var blob=kit.Open("Paw2.gz")
            ?? throw new FileNotFoundException("Paw2");
        using var stream=new GZipStream(blob,CompressionMode.Decompress);
        using var r=new BinaryReader(stream);
        if(kit.Rest==RestStyle.Repose)
        {
            if(!r.ReadBytes(4).AsSpan().SequenceEqual("KI02"u8))throw new InvalidDataException("KI02");
            Short=Intro=new(r,stride,true);Story=new(r,stride,true,ride:kit.Thunder);
            if(Intro.Name!="repose" || Intro.Frames!=(kit.Thunder?271:106) || Story.Name!="story" || Story.Frames!=(kit.Thunder?6260:3759) ||
                stream.ReadByte()!=-1)throw new InvalidDataException("Repose");
            MotionProfile.CheckLoop(Story);
            return;
        }
        if(!r.ReadBytes(4).AsSpan().SequenceEqual("KI01"u8))throw new InvalidDataException("KI01");

        Short=new(r,stride,true);Intro=new(r,stride,true);Story=new(r,stride,true);
        if(Short.Frames!=129 || Intro.Frames!=151 || Story.Frames!=6511 ||
           Short.Name!="direct" || Intro.Name!="full" || Story.Name!="story" || stream.ReadByte()!=-1)
            throw new InvalidDataException("Paw 03");
    }
}



internal enum ActionKey { SprintPivot, WalkPivot, IdlePivot, WalkStart, Dash, SprintStart, RunPivot }

internal sealed record TurnClip(Clip Clip,float[] Progress,PivotPath? Path=null)
{
    internal RootSample At(float seconds)
    {
        var x=Clip.At(seconds,Foot.Peet);
        float Read(float[] data)=>float.Lerp(data[x.A],data[x.B],x.Weight);
        float travel=Path is {} path?Read(path.Along):0;
        float load=Path is {Translating:true} motion?
            x.A>=motion.Peak?1:travel/motion.Along[motion.Peak]:0;
        return new(x,Read(Path?.Yaw??Progress),travel,load);
    }
    internal float Angle(float seconds)=>At(seconds).Angle;
}

internal sealed class TurnBank
{
    private readonly TurnClip[,] clips=new TurnClip[(int)ActionKey.RunPivot+1,2];
    internal TurnClip Get(ActionKey key,Side side)=>clips[(int)key,(int)side];
    internal static ActionKey Kind(StateKey key)=>key.Node switch
    {
        Node.TurnStand=>ActionKey.IdlePivot,
        Node.TurnStart=>key.Gait==Gait.Sprint?ActionKey.SprintStart:ActionKey.WalkStart,
        Node.Pivot=>key.Gait==Gait.Run?ActionKey.RunPivot:key.Gait==Gait.Sprint?ActionKey.SprintPivot:ActionKey.WalkPivot,
        _=>throw new ArgumentOutOfRangeException(nameof(key))
    };
    internal TurnBank(MotionKit kit,int stride)
    {
        using var paths=new BinaryReader(kit.Open("PivotTracks.bin")
            ?? throw new FileNotFoundException("PivotTracks"));
        if(!paths.ReadBytes(4).AsSpan().SequenceEqual("SPT1"u8))throw new InvalidDataException("Pivot format");
        string[] keys=["sprint_pivot","walk_pivot","idle_pivot","walk_turn","sprint_dash","sprint_turn","run_turn"];
        using var blob=kit.Open("Turns25.gz")
            ?? throw new FileNotFoundException("Turns25.gz");
        using var stream=new GZipStream(blob,CompressionMode.Decompress);
        using var b=new BinaryReader(stream);
        if(!b.ReadBytes(4).AsSpan().SequenceEqual("P2TR"u8) || b.ReadUInt16()!=clips.Length)
            throw new InvalidDataException("Turn bank");
        for(int i=0;i<keys.Length;i++)
        for(int j=0;j<2;j++)
        {
            var clip=new Clip(b,stride);
            if(clip.Name!=keys[i]+(j==0?"_r":"_l")) throw new InvalidDataException(clip.Name);
            var y=new float[clip.Frames];
            for(int f=0;f<y.Length;f++)
            {
                y[f]=b.ReadSingle();
                if(!(y[f] is >=0 and <=1) || (f>0 && y[f]<y[f-1])) throw new InvalidDataException("Turn progress");
            }
            if(y[0]!=0 || y[^1]!=(i==(int)ActionKey.Dash?0:1)) throw new InvalidDataException("Turn endpoints");
            clips[i,j]=new(clip,y,i<2?new PivotPath(paths,clip):null);
        }
        if(paths.BaseStream.ReadByte()!=-1 || stream.ReadByte()!=-1) throw new InvalidDataException("Unexpected turn data");
    }
}



internal sealed class DirectionLibrary
{
    private readonly Clip[] clips=new Clip[12];
    internal DirectionLibrary(MotionKit kit,int stride)
    {
        using var blob=kit.Open("Direction.gz")
            ?? throw new FileNotFoundException("Direction.gz");
        using var stream=new GZipStream(blob,CompressionMode.Decompress);
        using var r=new BinaryReader(stream);
        if(!r.ReadBytes(4).AsSpan().SequenceEqual("P2DR"u8)||r.ReadUInt16()!=12)throw new InvalidDataException("P2DR");
        for(int i=0;i<12;i++)
        {
            var c=clips[i]=new(r,stride);
            var tag=((Gait)(i/4+1)).ToString().ToLowerInvariant();
            if(c.Name!=tag+"_"+"lrud"[i%4] || c.Frames!=((i/4) switch {0=>65,1=>41,2=>33,_=>0}))
                throw new InvalidDataException(c.Name);
        }
        // Consume and validate the legacy hair trailer to keep P2DR compatible.
        for(int i=0;i<44;i++)
        {
            var h=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
            if(!(h.Length()<.65f))throw new InvalidDataException("Hair");
        }
        if(stream.ReadByte()!=-1)throw new InvalidDataException("Direction trailer");
    }
    internal Clip Bend(Gait gait,float rate)=>clips[((int)gait-1)*4+(rate>0?0:1)];
    internal Clip Grade(Gait gait,float up)=>clips[((int)gait-1)*4+(up>0?2:3)];
}
