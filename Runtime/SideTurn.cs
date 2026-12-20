using static Kinesis.MotionMath;
namespace Kinesis;

// MOVE_LEFT/RIGHT can mean "turn in place". Only arm after travelling
// under one mapped side, and never infer a press from an animation fade.
internal struct SideApproach
{
    internal const float Gap=.154f;
    private StrideKey key;
    private Gait gait;
    private float age,quiet,distance,heading;
    private bool loaded;
    internal static bool Compatible(Gait actual,Gait binding)=>
        actual==binding || actual is Gait.Sprint or Gait.Run && binding is Gait.Sprint or Gait.Run;

    internal Gait Observe(in FrameInput f,in StateKey state,float course,float speed,
        out StrideKey prior,out Gait reverse,out float incoming)
    {
        prior=StrideKey.None;reverse=Gait.Idle;incoming=0;
        var k=f.Input;
        var g=f.Binding.Gait;
        if(f.AutoRun || f.Binding.Paw || f.Jump.Known || state.Group==Branch.Jump || state.Turning ||
           !k.SideKey() && k is not (StrideKey.None or StrideKey.SideBoth))
        {this=default;return Gait.Idle;}
        if(key!=StrideKey.None && g!=Gait.Idle && !Compatible(gait,g))this=default;
        // A+D and a short neutral gap both wait for the opposite input.
        // Neither earns a movement step. Holding a key against a wall
        // cannot carry a stale approach into a later press.
        if(!k.SideKey())
        {
            quiet+=f.Dt;
            if(quiet>Gap || !loaded)this=default;
            return Gait.Idle;
        }
        if(TurnEnvelope.Opposite(key,k))
        {
            if(loaded && quiet<=Gap)
            {
                prior=key;reverse=gait;incoming=heading;
            }
            this=default;
            return Gait.Idle;
        }
        float relative=Wrap(course-f.Facing);
        bool across=f.Binding.Strafe!=0 && MathF.Sin(relative)*(k==StrideKey.Left?1:-1)>.88f;
        if(g==Gait.Idle || speed<(g==Gait.Walk?.55f:1.1f) || !across)
        {
            quiet+=f.Dt;
            if(quiet>.069f || speed>1.1f && !across)this=default;
            return Gait.Idle;
        }
        if(key!=k || quiet>.05f || Math.Abs(Wrap(heading-course))>.48f)this=default;
        key=k;heading=course;quiet=0;
        // move_b has no sprint strafe. Its 02l/r run binding can also
        // carry an actual sprint. Integrate distance over a short window
        // so one coalesced frame or a modest run buff cannot pick a dash.
        float elapsed=age+f.Dt;
        float mean=(distance+speed*f.Dt)/elapsed;
        age=Math.Min(.165f,elapsed);distance=mean*age;
        bool fast=g==Gait.Run && age>=.120f && mean>=(gait==Gait.Sprint?7.14f:7.53f);
        gait=fast?Gait.Sprint:g;
        loaded=age>=.10f && distance>=(gait==Gait.Walk?.13f:.30f);
        return gait;
    }
}
