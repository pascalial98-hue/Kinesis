namespace Kinesis;

// A lease is granted only after both the local animation callback and
// lightning renderer have delivered this session. All comparisons are on
// immutable values; an address is an identity token, never a cached pointer.
internal readonly record struct VeilTarget(nint Actor,nint Model,uint Entity,ushort Slot)
{
    internal bool Valid=>Actor!=0 && Model!=0 && Slot is 0 or PhotoOwner.Slot;
}
internal struct ThunderVeil
{
    internal VeilTarget Owner {get;private set;}
    private float before,written;
    private int session;
    private VeilTarget waking;
    private int wakingSession;
    private float restored;

    // Only our exact actor, model, slot and flight may continue through
    // scene culling. A foreign hide, even on a newly spawned local body,
    // must still trip the normal guard.
    internal readonly bool Holds(VeilTarget target,float alpha,in AerialFrame flight)=>
        target.Valid && flight.IsThunder && flight.Active && session>0 && flight.Serial==session &&
        target==Owner && written<before && Math.Abs(alpha-written)<.005f;

    internal readonly bool PermitsHidden(VeilTarget target,float alpha,in AerialFrame flight)=>
        Holds(target,alpha,flight) ||
        target.Valid && target==waking && flight.IsThunder && flight.Active && flight.Exiting &&
        flight.Serial==wakingSession && flight.Release<.12f && alpha>.0001f && Math.Abs(alpha-restored)<.005f;
    internal static float Requested(in AnimationFrame a,in StagePose shot,bool photo,bool recentDraw)
    {
        if(!a.Active || a.Input.Jump.Known || a.State.Group==Branch.Jump || !recentDraw ||
           !a.Aerial.IsThunder || shot.Photo!=photo || !shot.Time.Matches(a) ||
           !shot.Time.Aerial.IsThunder || shot.Time.Aerial.Exiting && !a.Aerial.Exiting)return 0;
        // A returning model may wake a tick after changing Alpha. Reveal
        // under the white pulse on the first confirmed return sample. Even
        // at low frame rates keep the original 53 ms hard restore bound.
        if(a.Aerial.Exiting && a.Aerial.Release>=.053f)return 0;
        var x=shot.Time.Aerial;
        if(x.Exiting)return .73f*(1-MotionMath.Ease(x.Release/.024f));
        // UpdateShow precedes Submit. On the way in the pose is from the
        // previous callback, while Alpha will be drawn with this tick's pose.
        // Only advance through one confirmed interval, never extrapolate
        // from the real-time clock or through a GPose pause.
        float age=x.Age;
        if(!a.Aerial.Exiting && a.Aerial.Age>=age && a.Aerial.Age-age<=Math.Min(.05f,a.Input.Dt+.0001f))
            age=a.Aerial.Age;
        // Give the white core a readable beat on the still-visible model.
        // Never extend the launch or the fully hidden flight.
        const float fadeStart=.061f;
        return MotionMath.Ease((age-fadeStart)/(ThunderClock.Vanish-fadeStart));
    }
    internal float? Change(VeilTarget target,float value,float amount,int serial=0)
    {
        if(!target.Valid || !(value is >=0 and <=1)){this=default;return null;}
        if(Owner!=target)this=default;
        if(amount<=0 || !float.IsFinite(amount))
        {
            bool ours=Owner.Valid && Math.Abs(value-written)<.005f;
            float original=before;
            this=default;
            // After restoring Alpha, the game can take another scene tick
            // to set IsVisible. This grace never grants opacity ownership.
            if(ours && serial>0){waking=target;wakingSession=serial;restored=original;}
            return ours?original:null;
        }
        if(!Owner.Valid || Math.Abs(value-written)>=.005f)
        {
            // Respect a concurrent camera fade or a new draw object.
            if(value<.0001f){this=default;return null;}
            Owner=target;before=value;
        }
        session=serial;
        written=before*(1-Math.Clamp(amount,0,1));
        return Math.Abs(value-written)>.0001f?written:null;
    }
}
