using static Kinesis.MotionMath;
namespace Kinesis;

// Local source clocks at 60 Hz. Choose the lead whose terminal support
// is closest to the native cadence. Clip suffixes name the moving leg.
internal static class RossiBlend
{
    internal static Side SideFor(Gait gait,MotionBank bank,in Playback b,Side fallback)
    {
        if(b.Gait!=gait || b.Strafe!=0 || b.Paw)return fallback;
        var playback=b.NativeLead && b.Length<=.4f?b with {Length=.8f}:b;
        if(!FootfallClock.TryForward(playback,out float target))return fallback;
        float Error(Side side)
        {
            var clip=bank.Pair(Gait.Idle,gait,side);
            return Math.Abs(PhaseError(clip.Out,target+clip.Duration/gait.Period()));
        }
        return Error(Side.Left)<Error(Side.Right)?Side.Left:Side.Right;
    }

    internal static Layers Entry(StateKey key,float duration,float clock)
    {
        // Walk uses the actual loop from frame 15. Hand off during the
        // first plant, with no second step from a separate start take.
        // A travelling dash has a deeper compression than a standing start.
        bool left=key.Side==Side.Left;
        (float enter,float overlap)=key.Gait switch
        {
            Gait.Walk=>(15f/60,14f/60),
            Gait.Run=>left?(.36868f,.624993f):(.367f,.60f),
            _ when duration<.82f=>(.38f*duration,left?.45552f:.45229f),
            _=>left?(.51553f,.42008f):(.54216f,.39113f)
        };
        // Reach the loop one source frame early, including at low render rates.
        float span=Math.Min(overlap,duration-enter-1/60f);
        float w=1-Ease((clock-enter)/span);
        return new(w,w,w);
    }
}
