using System.Reflection;
using static Kinesis.MotionMath;

namespace Kinesis;

internal enum AirCue : byte { None, Launch, Float, Land }

internal readonly record struct JumpSignal(AirCue Cue,float Seconds)
{
    internal static float Duration(AirCue cue)=>cue switch
    { AirCue.Launch=>3/30f, AirCue.Float=>29/30f, AirCue.Land=>14/30f, _=>0 };
    internal bool Known=>Cue!=AirCue.None;
    internal bool Valid=>Cue<=AirCue.Land && Seconds>=0 && Seconds<=Duration(Cue);
}

// All channels use the ordinary 82-joint Peet schema. No trajectory,
// input track, sound event, FF14 binding replacement or matching by name
// in the per-frame sampler.
internal sealed class JumpLibrary
{
    internal readonly bool Rossi;
    private readonly Clip[,] launches=new Clip[4,2];
    private readonly Clip[] falls=new Clip[2];
    private readonly Clip[,,] landings=new Clip[2,4,2];
    internal JumpLibrary(MotionKit kit,int joints)
    {
        Rossi=kit.Rossi;
        using var data=kit.Open("Jump51.gz");
        using var r=new BinaryReader(data);
        if(!r.ReadBytes(4).AsSpan().SequenceEqual("SJ51"u8))throw new InvalidDataException("Jump rig");
        Clip Read(string name,int gait,int count)
        {
            var clip=new Clip(r,joints);
            if(clip.Name!=name || clip.From!=(Gait)gait || clip.To!=clip.From || clip.Frames!=count)
                throw new InvalidDataException(name);
            return clip;
        }
        for(int i=0;i<2;i++)
        {
            string suffix=i==0?"_r":"_l";
            launches[0,i]=Read("jump_idle"+suffix,0,kit.IdleJumpFrames);
            launches[1,i]=launches[2,i]=Read("jump_run"+suffix,2,85);
            launches[3,i]=Read("jump_sprint"+suffix,3,85);
            falls[i]=Read("fall"+suffix,0,91);
            for(int k=0;k<2;k++)
            {
                string prefix=k==0?"land_":"heavy_";
                landings[k,0,i]=Read(prefix+"idle"+suffix,0,k==0?101:141);
                landings[k,1,i]=Read(prefix+"walk"+suffix,1,83);
                landings[k,2,i]=Read(prefix+"run"+suffix,2,53);
                landings[k,3,i]=Read(prefix+"sprint"+suffix,3,42);
            }
        }
        if(data.ReadByte()!=-1)throw new InvalidDataException("Extra jump data");
    }
    internal Clip Launch(Gait gait,Side side)=>launches[(int)gait,(int)side];
    internal Clip Fall(Side side)=>falls[(int)side];
    internal Clip Land(Gait gait,Side side,bool heavy)=>landings[heavy?1:0,(int)gait,(int)side];
}

// Timing of a visual jump. Only the native motion clips commit the launch
// and contact. Local vertical samples provide anticipation, never a player
// position, a ground query, or a prediction sent to a movement callback.
internal sealed class JumpPath(JumpLibrary clips)
{
    private float floor,previous,peak,descent,time,prepare,elapsed,acceleration,priorFall;
    private bool tracked,heavy,decided;
    private Gait lastGait;
    private Take landing;
    internal StepRelease Exit(float dt)
    {
        if(landing.Clip is not {} c)return default;
        float at=landing.Seconds+dt*landing.Rate;
        float span=Math.Min(c.Duration-at,c.To switch
            {Gait.Walk=>.50f,Gait.Run=>.394f,_=>.319f});
        return span>.05f?new(landing with {Seconds=at},0,span):default;
    }
    internal void Clear()
    {
        landing=default;tracked=heavy=decided=false;
        lastGait=Gait.Idle;acceleration=priorFall=0;
        floor=previous=peak=descent=time=prepare=elapsed=0;
    }
    private static Gait Travel(in FrameInput f,in Trajectory m,Gait fallback)
    {
        if(!m.Moving && (m.StillFor>.025f || f.Input==StrideKey.None))return Gait.Idle;
        if(!m.Moving)return fallback;
        if(f.Binding.Gait!=Gait.Idle && !f.Binding.Paw)return f.Binding.Gait;
        return m.Speed<3.55f?Gait.Walk:m.Speed<7.12f?Gait.Run:Gait.Sprint;
    }
    internal Demand Request(in StateKey current,in FrameInput f,in Trajectory motion,
        in PlantHint foot,float phase,float age)
    {
        var cue=f.Jump.Cue;
        bool inAir=current.InAir;
        var gait=Travel(f,motion,current.Gait);
        bool load=cue==AirCue.Launch && (!inAir || current.Node==Node.Fall && age>.15f);
        // A new edge can be reached before the previous landing has
        // finished. Require both a flight binding and vertical motion
        // during recovery, so a fading flight alone cannot lift a foot.
        float v=tracked?(f.Height-previous)/f.Dt:0;
        if(load || cue==AirCue.Float && !inAir && (current.Node!=Node.Land || Math.Abs(v)>.9f))
        {
            bool rising=v>.9f;
            // In a balanced idle, either foot can start. Use the idle
            // clock to break the tie without flipping on sub-mm noise.
            bool balanced=gait==Gait.Idle && foot.Pose.Usable &&
                Math.Max(foot.Pose.LeftHeight,foot.Pose.RightHeight)<.018f;
            var side=balanced?(f.Binding.Phase<.5f?Side.Right:Side.Left):foot.Usable?(foot.Side==0?Side.Left:Side.Right):
                foot.CatchSide is 0 or 1?(foot.CatchSide==0?Side.Left:Side.Right):
                phase is >.28f and <.78f?Side.Right:Side.Left;
            if(motion.Moving && current.Moving && f.Binding.Gait==Gait.Idle)gait=current.Gait;
            floor=tracked?previous:f.Height;
            peak=Math.Max(floor,f.Height);descent=prepare=elapsed=0;acceleration=20;priorFall=0;
            landing=default;heavy=decided=false;
            lastGait=gait;
            bool launch=load || rising;
            time=load?Math.Min(.038f,f.Jump.Seconds)*.52f:launch?.082f:0;
            previous=f.Height;tracked=true;
            return new(launch?Node.Takeoff:Node.Fall,gait,launch?Change.Lift:Change.Air,Side:side);
        }
        previous=f.Height;tracked=true;
        if(inAir)
        {
            elapsed+=f.Dt;
            peak=Math.Max(peak,f.Height);
            if(v<0 && priorFall>0)
                acceleration+=Damp(f.Dt,.052f)*(Math.Clamp((-v-priorFall)/f.Dt,4,68)-acceleration);
            priorFall=-v;
            descent+=Damp(f.Dt,.023f)*(-v-descent);
            if(gait!=Gait.Idle || motion.StillFor>.046f)lastGait=gait;
            if(cue is AirCue.Land or AirCue.None)
            {
                // Ignore a transient zero sample in a coalesced frame.
                if(motion.StillFor<.032f && f.Input!=StrideKey.None && gait==Gait.Idle)gait=lastGait;
                heavy=floor-f.Height>1.18f && peak-f.Height>1.35f;
                return new(Node.Land,gait,Change.Touch,Side:current.Side);
            }
            if(current.Node==Node.Takeoff && time>=1.104f)
            {
                time=0;prepare=0;
                return new(Node.Fall,current.Gait,Change.Air,Side:current.Side);
            }
            return default;
        }
        if(current.Node!=Node.Land)return default;
        if(f.Binding.Paw)return new(f.Binding.PawLoop?Node.Story:Node.PawIntro,Gait.Idle,Change.Synchronize);
        // The new ground intent always wins over the settle. Require a
        // real moving binding for recovery to stride, including A/D.
        bool mobile=motion.Moving && gait!=Gait.Idle;
        bool switched=mobile?current.Gait!=gait || f.Binding.Strafe!=0:
            current.Gait!=Gait.Idle && motion.StillFor>.041f;
        float loaded=current.Gait switch {Gait.Idle=>heavy?.94f:.72f,Gait.Walk=>.45f,Gait.Run=>.37f,_=>.31f};
        if(age<loaded && !(switched && age>=.042f))return default;
        if(mobile && f.Binding.Gait==Gait.Idle && age<loaded+.11f)return default;
        return mobile?new(Node.Stride,gait,Change.Recover):new(Node.Idle,Gait.Idle,Change.Recover);
    }

    internal AnimationFrame Sample(in StateKey key,Change cause,float age,in FrameInput input,
        in Trajectory motion,in Settings opt,bool adaptive)
    {
        float dt=input.Dt;
        Clip clip;
        float sample,rate=1,join;
        Take airLead=default,lowSpeed=default;
        float mix=0,between=0;
        if(key.InAir)
        {
            bool rising=key.Node==Node.Takeoff;
            if(rising)
            {
                clip=clips.Launch(key.Gait,key.Side);
                // Ease through the very first compression samples during
                // the 100 ms lead. Match the measured descent on short arcs.
                float fast=descent>.35f && time<.69f?1.23f:1;
                rate=.52f+.70f*Ease((age-.023f)/.064f)+(fast-1.22f)*Ease((age-.118f)/.112f);
                if(age>0)time+=dt*rate;
                sample=time;
                // A walk takes off between the two neighbouring speeds
                // in the source tree. All height comes from the host.
                if(key.Gait==Gait.Walk)
                {
                    lowSpeed=new(clips.Launch(Gait.Idle,key.Side),sample,rate);
                    between=.48f;
                }
                join=key.Gait==Gait.Idle?.107f:.149f;
            }
            else
            {
                clip=clips.Fall(key.Side);
                sample=age;
                join=.189f;
            }
            // Extend the receiving foot before ground contact. Abandon
            // the preview as the player falls past the departure plane.
            float h=input.Height-floor;
            float falling=Math.Max(1,descent);
            float remaining=h<0?h/falling:2*h/(falling+MathF.Sqrt(falling*falling+2*acceleration*h));
            float goal=descent>.5f && peak-floor>.18f && elapsed>.18f
                ?Ease((.254f-remaining)/.188f)*Ease((remaining+.23f)/.23f):0;
            prepare+=Damp(dt,.028f)*(goal-prepare);
            if(prepare>.002f)
            {
                if(!decided){arrival=lastGait;decided=true;}
                airLead=new(clips.Land(arrival,key.Side,false),0,0);
                mix=prepare*.981f;
            }
        }
        else
        {
            clip=clips.Land(key.Gait,key.Side,heavy);
            // Keep the impact on the contact frame. Open the authored
            // knee compression a little for the longer Peet lower leg and
            // regain source rate before the first recovery stride.
            float u=Unit((age-.048f)/.158f);
            float compression=heavy?.42f:key.Gait==Gait.Idle?.34f:.27f;
            rate=1-compression*(1-Ease(u));
            sample=age-compression*(Math.Min(age,.048f)+.158f*(u-u*u*u*(1-.5f*u)));
            join=heavy?.139f:.092f;
            if(clips.Rossi && !heavy)landing=new(clip,sample,rate);
        }
        var primary=new Take(clip,sample,rate,key.Node==Node.Fall);
        var pose=new PoseTree(new(primary,lowSpeed,between,default,Frac(sample/clip.Duration),rate/clip.Duration,1),
            default,Layers.Full,join,airLead,mix);
        // Reuse the damped accessory chains. The measured descent
        // lifts their tips slightly and decays into the landing impulse.
        float impact=key.InAir?-Math.Clamp(descent/5,-1,1)*.82f:
            (heavy?1.27f:1)*MathF.Exp(-age/.12f);
        var visual=new Warp(input.RigYaw,0,0,default,1,impact);
        return new(key,cause,age,pose,visual,input,motion,0,1,opt.Secondary,default,1,0,adaptive);
    }
    private Gait arrival;
}
