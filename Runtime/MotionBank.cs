using System.IO.Compression;
using System.Numerics;
using System.Reflection;

namespace Kinesis;

internal enum Gait : byte { Idle, Walk, Run, Sprint }
internal enum Foot : byte { Peet }
internal enum Side : byte { Right, Left }
internal enum Part : byte { Core, Leg, Hair, Ears, Tail, Garment }

internal readonly record struct Joint(byte Index, string Name, string Parent, Part Part, bool Live=false)
{
    // Indices here belong to the motion bank. Native skeleton indices vary by rig.
    // Keep these tracks in the clip format, but never drive the host's simulation.
    internal bool NativePhysics => Live || Part is Part.Hair or Part.Garment;

    internal static Part Group(int index) => index switch
    {
        54 or 55 or 56 or 63 => Part.Hair,
        57 or 58 => Part.Ears,
        >= 100 and <= 104 => Part.Tail,
        1 or 3 or 5 or 6 or 18 or 19 or 29 or 30 or 44 or 45 or 52 or 53 => Part.Leg,
        (>= 12 and <= 17) or (>= 23 and <= 28) or (>= 36 and <= 41) => Part.Garment,
        _ => Part.Core,
    };
}

internal readonly record struct Sample(Clip Clip, int A, int B, float Weight, Foot Foot)
{
    public Quaternion Rotation(int j)
    {
        var data = Clip.Rotations[(int)Foot];
        return Quaternion.Slerp(data[A * Clip.Stride + j], data[B * Clip.Stride + j], Weight);
    }

    public Vector3 Local(int index)
    {
        var data = index == 1 ? Clip.Waist : Clip.Lock;
        return Vector3.Lerp(data[A], data[B], Weight);
    }
}

internal sealed class Clip
{
    internal readonly string Name;
    internal readonly int Frames, Stride;
    internal readonly Gait From, To;
    internal readonly float In, Out;
    internal readonly Vector3[] Waist, Lock;
    internal readonly Quaternion[][] Rotations = new Quaternion[1][];
    internal float Duration => (Frames - 1) / 60f;

    internal Clip(BinaryReader reader, int stride, bool stage=false, bool ride=false)
    {
        Name = reader.ReadString();
        Stride = stride;
        Frames = reader.ReadUInt16();
        From = (Gait)reader.ReadByte(); To = (Gait)reader.ReadByte();
        In = reader.ReadSingle(); Out = reader.ReadSingle();
        if (Frames < 2 || Frames > (stage?6511:320) || From > Gait.Sprint || To > Gait.Sprint ||
            !(In >= 0 && In < 1 && Out >= 0 && Out < 1)) throw new InvalidDataException(Name);
        Waist = new Vector3[Frames]; Lock = new Vector3[Frames];
        for (var v = 0; v < 1; ++v)
        {
            var r = Rotations[v] = new Quaternion[Frames * stride];
            for (int i = 0; i < Frames; ++i)
            {
                var waist = V3(reader); var hair = V3(reader);
                if (!(waist.Y>.4f && waist.Y<(ride?1.74f:1.19f) && waist.Length()<(ride?1.8f:1.25f) &&
                    Math.Abs(waist.X) < (ride?.33f:.30f) && Math.Abs(waist.Z) < (stage?.40f:.33f) && hair.Length() < .14f))
                    throw new InvalidDataException(Name + " translation");
                if (v == 0) { Waist[i] = waist; Lock[i] = hair; }
                else if ((!stage && Vector3.DistanceSquared(waist, Waist[i]) > 1e-9f) ||
                         Vector3.DistanceSquared(hair, Lock[i]) > 1e-9f) throw new InvalidDataException(Name + " footwear");
                for (int j = 0; j < stride; ++j)
                {
                    var q = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    if (!(q.LengthSquared() is > .999f and < 1.001f)) throw new InvalidDataException(Name + " rotation");
                    r[i * stride + j] = q;
                }
            }
        }
    }

    private static Vector3 V3(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    internal Sample At(float seconds, Foot type)
    {
        var s = Math.Clamp(seconds * 60f, 0, Frames - 1);
        var a = (int)s;
        return new(this, a, Math.Min(Frames - 1, a + 1), s - a, type);
    }
    internal Sample Phase(float phase, Foot type) => At(phase * Duration, type);
}

internal sealed class MotionBank
{
    internal readonly Joint[] Joints;
    internal readonly MotionKit Kit;
    internal readonly Dictionary<string, Clip> Clips = new(StringComparer.Ordinal);
    private readonly Clip[] loops = new Clip[4];
    private readonly Clip?[,,] byState = new Clip[4, 4, 2];
    internal readonly TurnBank Turns;
    internal readonly PawLibrary Theatre;
    internal readonly KelubiGrip? Knife;
    internal readonly StaffLibrary? Staff;
    internal readonly ThunderLibrary? Thunder;
    internal Clip Paw => Clips["paw_hold"];
    internal Clip Lead => Clips["run_start"];
    internal Clip Cycle(Gait gait) => loops[(int)gait];
    internal Clip Pair(Gait from, Gait to, Side side) =>
        byState[(int)from, (int)to, (int)side] ?? throw new InvalidDataException($"{from}/{to}/{side}");

    internal readonly PostureMap Posture;
    internal readonly SideWalk SideSteps;
    internal readonly JumpLibrary Jumps;
    internal readonly DirectionLibrary Directions;
    internal MotionBank():this(true) { }
    internal MotionBank(bool fitShoulders):this(Catalog.First,fitShoulders) { }
    internal MotionBank(MotionKit kit,bool fitShoulders=true)
    {
        Kit=kit;
        using var blob = Kit.Open("Motion22.gz")
            ?? throw new FileNotFoundException("Motion22.gz");
        using var stream = new GZipStream(blob, CompressionMode.Decompress);
        using var reader = new BinaryReader(stream);
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("KM01"u8)) throw new InvalidDataException("KM01");

        if (reader.ReadUInt16() != 82) throw new InvalidDataException("Rig");
        Joints = new Joint[82];
        Turns=new(Kit,Joints.Length);
        Theatre=new(Kit,Joints.Length);Directions=new(Kit,Joints.Length);
        if(Kit.Staff)Staff=new(Kit,Joints.Length);
        if(Kit.Thunder)Thunder=new(Kit,Joints.Length);
        var used = new HashSet<string>();
        var channels=new HashSet<byte>();
        for (int j = 0; j < Joints.Length; ++j)
        {
            var idx = reader.ReadByte();
            var bone = reader.ReadString(); var parent = reader.ReadString();
            if (idx is 0 or 51 or > 104 || !channels.Add(idx) || !used.Add(bone) || bone is "n_root" or "j_ago" ||
                parent.Length is < 2 or > 64) throw new InvalidDataException(bone);
            var part=Joint.Group(idx);
            Joints[j] = new(idx,bone,parent,part,Live:Kit.HostTail && part==Part.Tail);
        }
        if (Joints[0].Index!=1 || Joints[0].Name!="n_hara" || Joints[0].Parent!="n_root" ||
            Joints[1].Index!=3 || Joints[1].Name!="j_kosi" || Joints[1].Parent!="n_hara" ||
            !Joints.Any(j=>j.Index==63 && j.Name=="j_kami_b")) throw new InvalidDataException("Pose channels");
        Posture=new(Joints);
        if(Kit==Catalog.Gilberta && Staff!=null)Staff.FitRider(Joints);
        // The second set already has fitted shoulders and a two-hand grip solve.
        var shoulders=fitShoulders && !Kit.FittedShoulders?new ShoulderFit(Joints):null;
        SideSteps=new(this,shoulders);Jumps=new(Kit,Joints.Length);
        if (reader.ReadUInt16() != 22) throw new InvalidDataException("Clip count");
        for (int i = 0; i < 22; ++i)
        {
            var c = new Clip(reader, Joints.Length);
            Clips.Add(c.Name, c);
            if(c.Name=="paw_hold") continue;
            if (c.From == c.To) loops[(int)c.From] = c;
            else if (c.Name != "run_start")
                byState[(int)c.From, (int)c.To, c.Name.EndsWith("_l", StringComparison.Ordinal) ? 1 : 0] = c;
        }
        if (stream.ReadByte() != -1 || loops.Any(c => c == null) || LeaderInvalid())
            throw new InvalidDataException("Incomplete bank");
        shoulders?.Embedded(this);
        if(Kit==Catalog.First)Knife=new(this);
        foreach (var from in Enum.GetValues<Gait>())
        foreach (var to in Enum.GetValues<Gait>())
        {
            if (from == to || (from != 0 && to != 0 && (int)from != (int)to + 1)) continue;
            _ = Pair(from, to, Side.Left); _ = Pair(from, to, Side.Right);
        }
    }
    private bool LeaderInvalid() => Lead.To != Gait.Run || Lead.From != Gait.Idle;
}
