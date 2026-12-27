namespace Kinesis;

// One short-lived permission from a committed local pose. There is no queue,
// delayed dispatch, gain adjustment or reference to a game sound resource.
internal readonly record struct GlideSteps(nint Actor,int Thread,long Stamp,long Deadline)
{
    internal static GlideSteps Observe(nint actor,int thread,long now,long maxTicks,
        in AnimationFrame current,in StagePose applied)
    {
        if(actor==0 || thread<=0 || maxTicks<=0 || !current.Active || current.Input.Jump.Known ||
           current.State.Group==Branch.Jump || !current.Aerial.Airborne ||
           !applied.Time.Matches(current) || !applied.Time.Aerial.Airborne ||
           !(applied.Time.Aerial.Weight is >0 and <=1) ||
           !(applied.Pelvis.LengthSquared() is >.98f and <1.02f) ||
           applied.Stamp<=0 || now<applied.Stamp ||
           now-applied.Stamp>=maxTicks || applied.Stamp>long.MaxValue-maxTicks)return default;
        return new(actor,thread,applied.Stamp,applied.Stamp+maxTicks);
    }

    // Only the two selectors verified in the local recording. Preserve any
    // new selector, nonzero variant, foreign character, stale or off-thread call.
    internal bool Skip(nint actor,int thread,long now,int id,int variant)=>
        actor!=0 && Actor==actor && thread==Thread && now>=Stamp && now<Deadline &&
        id is 34 or 35 && variant==0;
}
