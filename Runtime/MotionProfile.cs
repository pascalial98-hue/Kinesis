using System.Numerics;
using static Kinesis.MotionMath;
namespace Kinesis;

[Flags]
internal enum LiveSlot : byte { Idle=1,Walk=2,Run=4,Sprint=8,Transfers=16,Turns=32,Performance=64,All=127 }

// A pack has no executable code. It may supply only some roles, use the live
// game's pose for others, and inherit the remaining roles from the base bank.
internal sealed class MotionProfile
{
    internal static readonly MotionProfile Authored=new("authored","内置",0);
    internal static readonly MotionProfile Native=new("native","原生增强",LiveSlot.All);
    internal readonly string Key,Title;
    internal readonly LiveSlot Live;
    internal readonly float Fade,Upper,Lean,Inertia;
    private readonly Dictionary<string,Clip> replacements=new(StringComparer.Ordinal);
    private readonly Dictionary<string,TurnClip> pivots=new(StringComparer.Ordinal);
    private readonly Clip?[,] strafe=new Clip?[4,2];
    internal int Count=>replacements.Count;
    internal bool StockOnly=>Live==LiveSlot.All;
    internal bool Drive=>!Live.HasFlag(LiveSlot.Transfers) && !StockOnly;
    internal MotionProfile(string key,string title,LiveSlot live,float fade=.115f,float upper=.58f,float lean=1,float inertia=1)
    {Key=key;Title=title;Live=live;Fade=fade;Upper=upper;Lean=lean;Inertia=inertia;}

    internal static MotionProfile Read(string key,BinaryReader reader,MotionBank bank)
    {
        if(!reader.ReadBytes(4).AsSpan().SequenceEqual("SPM4"u8) || reader.ReadByte()!=1 ||
           reader.ReadUInt16()!=801 || reader.ReadByte()!=bank.Joints.Length)
            throw new InvalidDataException("Motion pack header / rig");
        foreach(var joint in bank.Joints)
            if(reader.ReadByte()!=joint.Index || reader.ReadString()!=joint.Name || reader.ReadString()!=joint.Parent)
                throw new InvalidDataException("Motion pack channel "+joint.Name);
        var name=reader.ReadString();
        var live=(LiveSlot)reader.ReadByte();
        float Param(float min,float max)
        {
            float x=reader.ReadSingle();
            return x>=min && x<=max?x:throw new InvalidDataException("Motion range");
        }
        if(name.Length is <1 or >48 || string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) || (live&~LiveSlot.All)!=0)
            throw new InvalidDataException("Motion label");
        var result=new MotionProfile(key,name,live,Param(.055f,.35f),Param(0,1),Param(0,1.3f),Param(0,1.5f));
        int count=reader.ReadByte();
        if(count>bank.Clips.Count+2*((int)ActionKey.RunPivot+1)+6)throw new InvalidDataException("Too many roles");
        for(int i=0;i<count;i++)
        {
            var item=new Clip(reader,bank.Joints.Length);
            if(item.Frames<7 || !result.replacements.TryAdd(item.Name,item))
                throw new InvalidDataException("Invalid or duplicate role");
            if(bank.Clips.TryGetValue(item.Name,out var inherited))
            {
                if(item.From!=inherited.From || item.To!=inherited.To || item.Frames!=inherited.Frames)
                    throw new InvalidDataException("Resample to the role phase grid first");
                if(item.From==item.To)CheckLoop(item);
                continue;
            }
            bool known=false;
            foreach(var side in new[]{Side.Left,Side.Right})
            {
                string suffix=side==Side.Left?"_l":"_r";
                if(item.From==item.To && item.From!=Gait.Idle &&
                   item.Name==item.From.ToString().ToLowerInvariant()+"_strafe"+suffix)
                {
                    CheckLoop(item);
                    result.strafe[(int)item.From,(int)side]=item;
                    known=true;
                    break;
                }
                for(int a=0;a<=(int)ActionKey.RunPivot;a++)
                {
                    var original=bank.Turns.Get((ActionKey)a,side);
                    var c=original.Clip;
                    if(item.Name!=c.Name)continue;
                    if(item.Frames!=c.Frames || item.From!=c.From || item.To!=c.To)
                        throw new InvalidDataException("Pivot / dash shape");
                    if(original.Path!=null)
                    {
                        var path=new PivotPath(reader,item);
                        result.pivots.Add(item.Name,new(item,path.Yaw,path));
                    }
                    else if((ActionKey)a!=ActionKey.Dash)
                        result.pivots.Add(item.Name,original with { Clip=item });
                    known=true;break;
                }
                if(known)break;
            }
            if(!known)throw new InvalidDataException("Unknown role "+item.Name);
        }
        if(reader.BaseStream.ReadByte()!=-1)throw new InvalidDataException("Motion pack trailer");
        return result;
    }
    internal static void CheckLoop(Clip c)
    {
        if(Vector3.Distance(c.Waist[0],c.Waist[^1])>.08f)throw new InvalidDataException("Open pelvis seam");
        var q=c.Rotations[0];
        for(int i=0;i<c.Stride;i++)
            if(MathF.Abs(Quaternion.Dot(q[i],q[q.Length-c.Stride+i]))<.95f)
                throw new InvalidDataException("Open loop seam "+c.Name);
    }
    internal Clip Resolve(Clip clip)=>replacements.TryGetValue(clip.Name,out var chosen)?chosen:clip;
    internal TurnClip Resolve(TurnClip turn)=>pivots.TryGetValue(turn.Clip.Name,out var chosen)?chosen:turn;
    internal Clip? Lateral(Gait gait,float side)=>strafe[(int)gait,(int)(side<0?Side.Left:Side.Right)];
    internal bool FromLive(StateKey k)
    {
        var slot=k.Turning?LiveSlot.Turns:k.Group==Branch.Performance?LiveSlot.Performance:
            k.Node==Node.Idle?LiveSlot.Idle:k.Node!=Node.Stride?LiveSlot.Transfers:
            k.Gait==Gait.Walk?LiveSlot.Walk:k.Gait==Gait.Run?LiveSlot.Run:LiveSlot.Sprint;
        return (Live&slot)!=0;
    }
}

internal readonly record struct PoseSources(float Live,float Lateral,float Upper,Take Side,bool Stock=false,Clip? BaseReference=null,SideBlend Entry=default)
{
    internal bool NativeSide=>Lateral>0 && Side.Clip==null;
    internal float Weight(in Joint b)
    {
        float w=Entry.Moving?Entry.Weight(b,Lateral):Lateral;
        return b.Part switch
        {
            Part.Leg=>w,
            Part.Core=>w*Upper,
            _=>Side.Clip==null?0:w
        };
    }
}

internal sealed class SourceMixer(SideWalk steps)
{
    private readonly FootfallClock sideTime=new();
    private float lateral,cycle,rate;
    private Clip? side;
    private SideEntry entry;
    internal void Clear(){sideTime.Reset();lateral=cycle=rate=0;side=null;entry=default;}
    internal PoseTree Bind(MotionProfile pack,in PoseTree tree,StateKey key,in FrameInput f,in PlantHint foot,bool adaptive,bool straight,float rejoin)
    {
        // Strafe poses are read from the current animation callback. There
        // is no replay of stale native samples or assumption about PAP order.
        float axis=f.Binding.Strafe;
        float target=Unit(Math.Abs(axis))*(key.Node==Node.Stride?1:rejoin);
        if(pack.StockOnly)target=0;
        if(target>0)
        {
            bool authored=pack==MotionProfile.Authored && key.Gait==Gait.Walk;
            var next=authored?steps.Get(axis):pack.Lateral(key.Gait,axis);
            if(side!=next && lateral>0 && (side==null || !pack.FromLive(key) && next==null))target=0;
            else if(authored && next!=null)
            {
                // Stay on the game's left/right event clock even as a
                // movement buff changes the frequency of the walk loop.
                float beat=FootfallClock.Target(f.Binding);
                if(next!=side)
                {
                    rate=Gait.Walk.Nominal()/steps.Metres;
                    sideTime.Reset();
                    cycle=steps.Match(next,foot,f.Binding.SidePhase,rate);
                }
                else
                {
                    rate=sideTime.Advance(cycle,beat,Gait.Walk.Nominal()/steps.Metres,f.Dt);
                    cycle=Frac(cycle+f.Dt*rate);
                }
                side=next;
            }
            else {side=next;cycle=f.Binding.SidePhase;rate=next==null?0:1/next.Duration;}
        }
        var blend=entry.Advance(ref lateral,target,key,f,foot,tree.Basis.Rate,pack.Fade,
            adaptive && pack==MotionProfile.Authored,straight);
        if(lateral<=0){side=null;}
        if(target==0 && side!=null)cycle=Frac(cycle+f.Dt*rate);
        float mix=Ease(lateral);
        var custom=side!=null?new Take(side,cycle*side.Duration,rate*side.Duration,true):default;
        Take Resolve(Take t)=>t.Clip==null?t:t with {Clip=pack.Resolve(t.Clip)};
        var b=tree.Basis;
        var low=Resolve(b.Low);
        var layer=new PoseSources(pack.FromLive(key)?1:0,mix,steps.Contains(side)?1:pack.Upper,custom,pack.StockOnly,
            low.Clip==b.Low.Clip?null:b.Low.Clip,blend);
        return tree with {Basis=b with {Low=low,High=Resolve(b.High)},
            BrakeLead=Resolve(tree.BrakeLead),Sources=layer};
    }
}
