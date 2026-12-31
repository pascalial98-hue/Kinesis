using System.Numerics;

namespace Kinesis;

internal readonly record struct Playback(Gait Gait, float Phase, bool NativeLead = false, bool Paw = false, bool PawLoop = false, float ClipSeconds=0,float Length=0,float Strafe=0,float SidePhase=0,float LoopLength=0)
{
    internal float Period => Paw ? 2.5f : NativeLead ? (Length is >.4f and <1.3f ? Length : .800f) : Gait switch
    {
        Gait.Walk => 64f / 60f, Gait.Run => 40f / 60f, Gait.Sprint => .700f / 1.30f, _ => 2,
    };
}

internal readonly record struct PlantHint(int Side, float Height, float HeelZ, int CatchSide=-1,LegDescriptor Pose=default,Vector3 VelocityL=default,Vector3 VelocityR=default,Balance Body=default)
{
    internal bool Usable => Side is 0 or 1 && Height is >-.12f and <.033f && Math.Abs(HeelZ)<1;
    internal static PlantHint Air => new(-1,1,0);
}



internal struct BonePose
{
    public Quaternion Rotation;
    public Vector3 Offset;
    public BonePose(Quaternion rotation, Vector3 translation) => (Rotation, Offset) = (rotation, translation);
    public static BonePose Mix(BonePose a, BonePose b, float t) =>
        new(Quaternion.Slerp(a.Rotation, b.Rotation, t), Vector3.Lerp(a.Offset, b.Offset, t));
}

internal readonly record struct Gains(bool Transitions, float Ears, float Tail)
{
    public static readonly Gains Normal = new(true, .51f, .84f);
    internal float Value(Part part) => part switch
    {
        Part.Tail => Tail, Part.Ears => Ears, _ => 0,
    };
}


// Lateral covers ambiguous combinations and old traces without signed keys.
internal enum StrideKey
{
    None, Forward, Back, Both, Lateral, Other, Left, Right, SideBoth,
    ForwardLeft, ForwardRight, BackLeft, BackRight
}
internal static class StrideKeys
{
    internal static bool SideKey(this StrideKey k)=>k is StrideKey.Left or StrideKey.Right;
    internal static bool Single(this StrideKey k)=>k is StrideKey.Forward or StrideKey.Back || k.SideKey();
    internal static bool Diagonal(this StrideKey k)=>k is >=StrideKey.ForwardLeft and <=StrideKey.BackRight;
    internal static bool Direction(this StrideKey k)=>k.Single() || k.Diagonal();
    internal static bool GroundKey(this StrideKey k)=>k==StrideKey.None || k.Single() || k.Chord();
    internal static bool Chord(this StrideKey k)=>k is StrideKey.Both or StrideKey.SideBoth;
    internal static StrideKey Pair(this StrideKey k)=>k.SideKey()?StrideKey.SideBoth:StrideKey.Both;
    internal static float ViewOffset(this StrideKey k)=>k switch
    {
        StrideKey.Left=>MathF.PI*.5f, StrideKey.Right=>-MathF.PI*.5f,
        StrideKey.ForwardLeft=>MathF.PI*.25f, StrideKey.ForwardRight=>-MathF.PI*.25f,
        StrideKey.BackLeft=>MathF.PI*.75f, StrideKey.BackRight=>-MathF.PI*.75f,
        StrideKey.Back=>MathF.PI, _=>0
    };
    internal static StrideKey SideButtons(bool left,bool right)=>left
        ?right?StrideKey.SideBoth:StrideKey.Left
        :right?StrideKey.Right:StrideKey.None;

    internal static ObservedStride Resolve(bool forward,bool back,StrideKey side,bool jump,bool automatic)
    {
        if(side.SideKey() && forward!=back && !automatic)
        {
            bool left=side==StrideKey.Left;
            var diagonal=forward?(left?StrideKey.ForwardLeft:StrideKey.ForwardRight)
                :(left?StrideKey.BackLeft:StrideKey.BackRight);
            return new(diagonal,jump);
        }
        if(side!=StrideKey.None)
            return new(forward || back || automatic?StrideKey.Lateral:side,jump,automatic);
        if(automatic)return new(StrideKey.None,jump,true);
        return new(forward?back?StrideKey.Both:StrideKey.Forward:back?StrideKey.Back:StrideKey.None,jump);
    }
}

// Automatic travel is a visual forward intent, never a manual edge.
// The drive never sees a synthetic W, even on the tick which toggled it.
internal readonly record struct ObservedStride(StrideKey Physical,bool Jump,bool AutoRun=false)
{
    internal StrideKey Visual=>AutoRun && Physical==StrideKey.None?StrideKey.Forward:Physical;
    internal StrideKey Manual=>AutoRun?StrideKey.None:Physical;
}

internal readonly record struct Settings(bool Transitions,bool Turns,bool CameraTurns,bool Dash,
    bool LongRecovery,bool AutoPaw,bool Theatre,float IdleDelay,float BodySway,bool Secondary,MotionProfile? Profile=null,bool Adaptive=true,bool JumpMotion=true,float BodyInertia=1,bool BuiltInIdle=false,bool ThunderEnabled=true,bool SkipEnabled=true)
{
    internal static Settings Default=>new(true,true,true,true,true,false,true,3.5f,1,true);
}

// Values cross the boundary in one direction. No references to an actor,
// shell, animation controls, input queue, service, event writer or packet.
internal readonly record struct FrameInput(float Dt,Vector2 Position,float Height,float Scale,
    float Facing,float RigYaw,float View,Playback Binding,StrideKey Input,bool Eligible=true,Footfall Travel=default,JumpSignal Jump=default,bool AutoRun=false)
{
    internal bool LateralInput=>Input==StrideKey.Lateral || Input.Diagonal() && Binding.Strafe!=0;
    internal bool Valid=>Eligible && !(AutoRun && Travel.Active) && Jump.Valid && (!Jump.Known || !Travel.Active && !Binding.Paw) && Dt is >=.00035f and <=.095f &&
        Scale is >.40f and <2.5f && float.IsFinite(Position.LengthSquared()+Height+Facing+RigYaw) &&
        (!Travel.Active || (Travel.Mode is >=Roll.Release and <=Roll.Arc && Travel.Gait is Gait.Walk or Gait.Sprint && Travel.Gain is >=0 and <=1 &&
          Travel.Elapsed is >=0 and <1.5f && float.IsFinite(Travel.Metres+Travel.Scheduled+Travel.Prior+Travel.Peak+Travel.Asked+Travel.Granted+Travel.Native+Travel.Slope))) &&
        Input is >=StrideKey.None and <=StrideKey.BackRight && (!Binding.PawLoop || Binding.Paw) &&
        Binding.Strafe is >=-1 and <=1 && Binding.SidePhase is >=0 and <=1 &&
        (Binding.Strafe==0 || !Binding.Paw && Binding.Gait!=Gait.Idle) &&
        Binding.Gait<=Gait.Sprint && Binding.Phase is >=0 and <=1 &&
        (!Binding.Paw || Binding.Length is >.01f and <120 && Binding.ClipSeconds>=0 &&
          Binding.ClipSeconds<=Binding.Length+.025f && Binding.Gait==Gait.Idle);
}

internal enum Branch { Released, Standing, Travelling, Performance, Jump }
internal enum Node { Off, Idle, Start, Dash, Stride, Downshift, Brake, Pivot, TurnStart, TurnStand, PawIntro, PawHold, Story, Takeoff, Fall, Land }
internal enum Change { None, Acquire, Disable, Accelerate, Settle, Shift, Reverse, Sweep, Lateral, Face, Release, Resume, Intro, Synchronize, SkipJump, Demo, Finish, LateralStop, Lift, Air, Touch, Recover }
internal enum PivotMode { None, Keys, Curve, Departure, Stationary }

internal readonly record struct Demand(Node Node,Gait Gait,Change Cause,PivotMode Mode=PivotMode.None,float Arc=0,Side? Side=null)
{
    internal bool Requested=>Cause!=Change.None;
}
internal readonly record struct StateKey(Node Node,Gait Gait,PivotMode Mode,Side Side,int Serial)
{
    internal Branch Group=>Node switch
    {
        Node.Off=>Branch.Released,
        Node.Takeoff or Node.Fall or Node.Land=>Branch.Jump,
        Node.Idle or Node.TurnStand=>Branch.Standing,
        Node.PawHold or Node.PawIntro or Node.Story=>Branch.Performance,
        _=>Branch.Travelling
    };
    internal bool InAir=>Node is Node.Takeoff or Node.Fall;
    internal bool Turning=>Mode!=PivotMode.None;
    internal bool Moving=>Node is Node.Start or Node.Dash or Node.Stride or Node.Downshift or Node.Pivot or Node.TurnStart;
}
internal readonly record struct Take(Clip? Clip,float Seconds,float Rate,bool Loop=false)
{
    internal Sample SampleAt(float ahead)
    {
        var c=Clip!;
        float t=Seconds+ahead*Rate;
        return c.At(Loop?MotionMath.Frac(t/c.Duration)*c.Duration:t,Foot.Peet);
    }
}
internal readonly record struct Layers(float Core,float Legs,float Secondary)
{
    internal float For(Part p)=>p switch{Part.Leg=>Legs,Part.Core=>Core,_=>Secondary};
    internal static Layers Full=>new(1,1,1);
}
internal readonly record struct DirectionPose(Clip? Curve,Clip? Grade,float Bend,float Slope,
    Clip? Opposite=null,float LivePhase=0);
internal readonly record struct StridePose(Take Low,Take High,float Ratio,DirectionPose Direction,float Phase,float Rate,float Stretch);
internal readonly record struct StepRelease(Take Source,float Age,float Span)
{
    internal bool Active=>Source.Clip!=null && Age<Span;
    internal float Weight=>1-MotionMath.Ease(Age/Span);
}
internal readonly record struct PoseTree(StridePose Basis,Take Action,Layers Mask,float JoinSeconds,
    Take BrakeLead=default,float BrakeWeight=0,RootSample Root=default,PoseSources Sources=default,Take Landing=default,float LandingMix=0,StepRelease WalkOff=default,
    StepTiming Timing=default,SkipBlend Skip=default)
{
    // Fade weights and GPose advance on the nominal clock. Only the
    // sampled pose (including the inertializer's look-ahead) is retimed.
    internal float ActionTime=>Timing.Sample(Action.Seconds);
    internal Sample SampleAction(float ahead)=>Timing.Delay>0
        ?Action.Clip!.At(Timing.Sample(Action.Seconds+ahead*Action.Rate),Foot.Peet)
        :Action.SampleAt(ahead);
}
internal readonly record struct Warp(float Heading,float Authority,float Look,Vector2 WeightShift,float Stride,float Impact,float Lean=0,float TurnLeft=0);
internal readonly record struct AnimationFrame(StateKey State,Change Cause,float Age,PoseTree Tree,Warp Warp,
    FrameInput Input,Trajectory Motion,float Bend,float Depth,bool Secondary,MotionPlan Plan=default,float Inertia=1,float SweepDelay=0,bool Adaptive=false,float BodyInertia=0,int Cycle=0,AerialFrame Aerial=default,bool GaitChange=false)
{
    internal float ArcClock=>Age-SweepDelay;
    internal bool Active=>State.Node!=Node.Off;
}
