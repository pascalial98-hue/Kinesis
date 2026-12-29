using static Kinesis.MotionMath;
namespace Kinesis;

// Both RunStartRotate clips were authored at 60 Hz. The second half
// repeats the outgoing run. Give that back to the continuous stride
// clock after the catch, including its normal speed and footfall sync.
internal static class JogTurn
{
    internal const float Join=.127f,Loaded=20/60f,End=40/60f;
    internal static float Entry(bool left)=>
        Frac(StrideClock.Centre(Gait.Run)+(left?.5f:0)-44/40f);
    internal static float Catch(float age)=>
        Ease((age-.165f)/.078f)*(1-Ease((age-.325f)/.145f));
    // Retain the take-off foot. If the continuing loop needs the
    // opposite catch, move to its paired take during the airborne beat.
    internal static float LandingWeight(PivotMode mode,float time)=>
        Ease((time-(mode==PivotMode.Curve?.067f:.100f))/.094f);
    internal static float Influence(float time)=>
        1-Ease((time-Loaded)/(End-Loaded));
}
