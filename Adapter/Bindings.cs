namespace Kinesis;

// Keep the forward and standing slots separately. During the native fade,
// the highest weight can belong to a clip the player has already left.
internal struct Bindings
{
    private Playback forward, standing, paw;
    private float walkWeight, idleWeight, pawWeight,sideWeight,sideSign,sidePhase;
    private Gait sideGait;
    private float jumpWeight;
    internal JumpSignal Jump {get;private set;}
    internal JumpSignal FloatCue {get;private set;}
    internal JumpSignal ContactCue {get;private set;}
    private float floatWeight,contactWeight;
    internal bool Blocked { get; private set; }
    private float shareWeight;
    internal Playback ShareClip {get;private set;}
    internal int ShareSlot {get;private set;}
    internal readonly Playback SharedAt(int slot,MotionKit? kit=null)
    {
        if(ShareSlot!=slot || !ShareClip.Paw)return default;
        var pack=Idle03Pack.For(kit??Catalog.First);
        bool loop=ShareClip.PawLoop;
        if(MathF.Abs(ShareClip.Length-pack.PapSeconds(loop))>=.004f)return default;
        float length=pack.LocalSeconds(loop),time=Math.Min(ShareClip.ClipSeconds,length);
        return ShareClip with {Length=length,ClipSeconds=time,Phase=loop?1:time/length};
    }
    internal int StandingIndex {get;private set;}
    internal bool NativeStrafe {get;private set;}
    internal bool HasMotion => walkWeight > 0 || sideWeight>0;
    internal bool HasIdle => idleWeight > 0 || pawWeight > 0;
    internal bool Valid => !Blocked && !Jump.Known && (HasMotion || HasIdle);

    internal void Add(ReadOnlySpan<byte> name, float seconds, float duration, float weight,bool ownStanding=false,int body=Midlander.Reference)
    {
        if(!Midlander.Supports(body)){Blocked=true;return;}
        if (Blocked || !(weight > 0 && float.IsFinite(weight) && float.IsFinite(seconds) &&
            float.IsFinite(duration) && duration > .002f)) return;
        if(weight>.015f && weight>shareWeight && StandingSlot(name) && Idle03Files.Supported(name[10]-'0',body) &&
           Idle03Pack.Known(name[12]=='2',duration))
        {
            // Keep the actual PAP cursor even when a fading vanilla stance
            // is still the highest-weight controller in the body skeleton.
            bool loop=name[12]=='2';
            ShareSlot=name[10]-'0';
            float time=Math.Clamp(seconds,0,duration);
            ShareClip=new(Gait.Idle,loop?1:time/duration,Paw:true,PawLoop:loop,ClipSeconds:time,Length:duration);
            shareWeight=weight;
        }
        // Only numbered standing cposes. Sit, chair, weapon, mount and
        // unrelated emotes are left alone. Ignore the native cycle length.
        if(ownStanding && StandingSlot(name))
        {
            if(weight>idleWeight)
            {
                idleWeight=weight;
                StandingIndex=name[10]-'0';
                standing=new(Gait.Idle,MotionMath.Frac(seconds/duration),Length:duration);
            }
            return;
        }
        // The supported move_a resources share three jump clips. A
        // similarly named emote or a different animation length is a veto.
        if(name.StartsWith("cbnm_jump"u8))
        {
            if(weight<=.015f)return;
            var cue=name.StartsWith("cbnm_jump_1\0"u8)?AirCue.Launch:
                name.StartsWith("cbnm_jump_2\0"u8)?AirCue.Float:
                name.StartsWith("cbnm_jump_3\0"u8)?AirCue.Land:AirCue.None;
            if(cue==AirCue.None || Math.Abs(duration-JumpSignal.Duration(cue))>.0035f ||
               seconds<-.004f || seconds>duration+.025f){Blocked=true;return;}
            // A new anticipation or contact can be a lower-weight clip
            // than the previous cycle. Do not revisit that cycle on fade.
            static int Order(AirCue c)=>c switch
            { AirCue.Launch=>3,AirCue.Land=>2,AirCue.Float=>1,_=>0 };
            var found=new JumpSignal(cue,Math.Clamp(seconds,0,JumpSignal.Duration(cue)));
            if(cue==AirCue.Float && weight>floatWeight){FloatCue=found;floatWeight=weight;}
            if(cue==AirCue.Land && weight>contactWeight){ContactCue=found;contactWeight=weight;}
            if(Order(cue)>Order(Jump.Cue) || cue==Jump.Cue && weight>jumpWeight)
            {
                Jump=found;
                jumpWeight=weight;
            }
            return;
        }
        bool lead = false;
        // Only the four loop bindings present in the local move_b.pap.
        // Unrecognized starts, odd timings and emotes still veto the pose.
        if(name.StartsWith("cbnm_01l"u8) || name.StartsWith("cbnm_01r"u8) ||
           name.StartsWith("cbnm_02l"u8) || name.StartsWith("cbnm_02r"u8))
        {
            bool walk=name[6]=='1';
            float native=Midlander.Frames(body,walk?Gait.Walk:Gait.Run,side:true)/60f;
            if(!name[8..].StartsWith("_lp0\0"u8) ||
               (Math.Abs(duration-native)>.0035f && Math.Abs(duration-(walk?1:40/60f))>.0035f))
            {Blocked=true;return;}
            if(weight>sideWeight)
            {
                sideGait=walk?Gait.Walk:Gait.Run;sideWeight=weight;
                sidePhase=MotionMath.Frac(seconds/duration);
                sideSign=name[7]=='l'?-1:1;
                NativeStrafe=true;
            }
            return;
        }
        Gait g;
        if (name.StartsWith("cbnm_01f_lp0\0"u8)) g=Gait.Walk;
        else if (name.StartsWith("cbnm_02f_f\0"u8)) { g=Gait.Run; lead=true; }
        else if (name.StartsWith("cbnm_02f_lp0\0"u8)) g=Gait.Run;
        else if (name.StartsWith("cbnm_sprint_lp0\0"u8)) g=Gait.Sprint;
        else if (name.StartsWith("cbnm_id0\0"u8)) g=Gait.Idle;
        else if ((name.StartsWith("cbem_pose03_1\0"u8) && (Math.Abs(duration-2.5f)<.0035f || Math.Abs(duration-128/60f)<.0035f)) ||
                 name.StartsWith("cbem_pose03_2lp\0"u8))
        {
            // The known intro has a standing lead-in. A loop is observed to
            // re-arm launches; it is never altered just for being active.
            if(weight>pawWeight)
            {
                pawWeight=weight;
                paw=new(Gait.Idle, name.StartsWith("cbem_pose03_1\0"u8) ?
                    Math.Clamp(seconds/duration,0f,1f) : 1f, false, true, name.StartsWith("cbem_pose03_2lp\0"u8),Math.Clamp(seconds,0,duration),duration);
            }
            return;
        }
        else
        {
            if (weight>.015f && (name.StartsWith("cbem_"u8) ||
                name.StartsWith("cbnm_01b"u8) || name.StartsWith("cbnm_02b"u8))) Blocked=true;
            return;
        }
        float expected=lead ? .800f : g switch { Gait.Walk=>64/60f,Gait.Run=>40/60f,Gait.Sprint=>.700f,_=>2 };
        float vanilla=g switch {Gait.Walk=>1,Gait.Sprint=>40/60f,Gait.Idle=>80/30f,_=>expected};
        float measured=Midlander.Frames(body,g,lead)/60f;
        if (Math.Abs(duration-expected)>=.0035f && Math.Abs(duration-vanilla)>=.0035f && Math.Abs(duration-measured)>=.0035f)
        {
            if(weight>.015f) Blocked=true;
            return;
        }
        float phase=seconds/duration;
        if(g==Gait.Idle && weight>idleWeight)StandingIndex=0;
        var p=new Playback(g,lead?Math.Clamp(phase,0f,1f):phase-MathF.Floor(phase),lead,Length:duration,
            LoopLength:lead?Midlander.Frames(body,Gait.Run)/60f:0);
        if(g==Gait.Idle)
        {
            if(weight>idleWeight) { idleWeight=weight; standing=p; }
        }
        else if(weight>walkWeight) { walkWeight=weight; forward=p; }
    }

    internal static bool StandingSlot(ReadOnlySpan<byte> name) =>
        name.Length>=14 && name.StartsWith("cbem_pose0"u8) && name[10] is >=(byte)'1' and <=(byte)'6' &&
        (name[11..].StartsWith("_1\0"u8) || name[11..].StartsWith("_2lp\0"u8));

    internal Playback Select(bool travelling)
    {
        if(NativeStrafe && (travelling || !HasIdle || sideWeight>.10f))
        {
            var p=sideWeight>=walkWeight?new Playback(sideGait,sidePhase):forward;
            float weight=sideWeight/Math.Max(.00001f,walkWeight+sideWeight+idleWeight);
            return p with {Strafe=sideSign*Math.Min(1,weight),SidePhase=sidePhase};
        }
        if(HasMotion && (!HasIdle || (travelling && walkWeight>.001f))) return forward;
        return pawWeight>0 && (idleWeight==0 || pawWeight>.0025f) ? paw : standing;
    }
}

// The gap budget covers a missed binding, never an incompatible animation.
// All state here is value data. No delayed access to game objects.
internal sealed class PhaseBridge
{
    private Playback previous;
    private bool valid;
    private float age;
    internal int Held { get; private set; }
    private JumpSignal air;
    private float missing,slower,coveredPhase=-1;
    private Gait coveredGait;
    private bool coveredStride;
    private JumpSignal fadingContact;
    internal void Reset() { valid=false; age=missing=slower=0;coveredPhase=-1;coveredStride=false; air=fadingContact=default; }

    // A new launch can overlap the outgoing contact. Only mask the
    // *same* advancing contact clock. A restarted clock wins at once,
    // even when its weight is lower than the outgoing fall control.
    private JumpSignal Current(in Bindings live)
    {
        var land=live.ContactCue;
        if(live.Jump.Cue==AirCue.Launch)fadingContact=land;
        else if(fadingContact.Known)
        {
            if(land.Known && land.Seconds+.004f>=fadingContact.Seconds)
            {
                fadingContact=land;
                return live.FloatCue;
            }
            fadingContact=default;
        }
        return live.Jump;
    }
    internal bool TryMotion(in Bindings live,bool jumping,bool enabled,float speed,float dt,
        out Playback result,out JumpSignal signal,bool coveredThunder=false,bool pendingIdle03=false)
    {
        result=default;signal=default;
        if(live.Blocked || !float.IsFinite(speed) || dt is not (>=.00035f and <=.095f) ||
           (!enabled && (jumping || live.Jump.Known)))
        {Reset();return false;}
        var current=Current(live);
        if(!current.Known && !jumping)
        {
            // At a hard end to the airborne slot take the live ground
            // pose immediately. Never extrapolate a pre-jump foot phase.
            if(air.Known && !live.Valid)
            {
                missing+=dt;
                if(!valid || missing>.060f){Reset();return false;}
                result=previous;signal=air;Held++;return true;
            }
            if(air.Known)Reset();
            // A transparent body can lose the ground control, or leave
            // its cursor frozen on the final sprint frame. Use measured
            // speed only for that case. Any new ground pose wins at once.
            var observed=coveredThunder && live.Valid?live.Select(speed>.14f):default;
            // A swap can report one genuine Idle sample before culling the
            // control. Keep eligibility only through this already hidden
            // flight. Never infer a new launch or override a live downshift.
            coveredStride=coveredThunder && valid && (coveredStride || previous.Gait==Gait.Sprint);
            bool frozen=observed.Gait==coveredGait && observed.Phase==coveredPhase &&
                (observed.Gait==Gait.Sprint || observed.Gait==Gait.Idle && speed>=7.12f);
            coveredPhase=coveredThunder && live.Valid?observed.Phase:-1;
            coveredGait=observed.Gait;
            if(coveredStride && (!live.Valid || frozen) && !previous.Paw && !observed.Paw &&
               previous.Strafe==0 && !live.NativeStrafe)
            {
                slower=speed<7.12f?slower+dt:0;
                var measured=slower<.055f?Gait.Sprint:speed<=.35f?Gait.Idle:speed<3.55f?Gait.Walk:Gait.Run;
                var phase=MotionMath.Frac(previous.Phase+dt/measured.Period());
                result=previous=new(measured,phase);
                age=0;Held++;return true;
            }
            slower=0;
            return Try(live,speed,dt,out result,pendingIdle03);
        }
        if(current.Known)
        {
            signal=current;
            missing=0;
        }
        else
        {
            // A condition bit can arrive before the first animation
            // callback. Only bridge short gaps from a known local pose.
            missing+=dt;
            if(!valid || missing>.080f){Reset();return false;}
            if(!air.Known)
            {
                if(previous.Paw){Reset();return false;}
                result=previous;return true;
            }
            signal=air with {Seconds=Math.Min(JumpSignal.Duration(air.Cue),air.Seconds+dt)};
            Held++;
        }
        var gait=speed<=.35f?Gait.Idle:speed<3.55f?Gait.Walk:speed<7.12f?Gait.Run:Gait.Sprint;
        if(live.HasMotion || live.HasIdle)
        {
            var pose=live.Select(speed>.14f);
            if(!pose.Paw && (pose.Gait!=Gait.Idle || speed<.35f))
                previous=pose;
            else previous=new(gait,0);
        }
        else if(!valid || previous.Paw || previous.Gait==Gait.Idle && speed>.35f)
            previous=new(gait,0);
        else if(previous.Strafe!=0 || previous.NativeLead)
            previous=new(previous.Gait,previous.Phase);
        result=previous;
        valid=true;age=0;air=signal;
        return true;
    }
    internal bool Try(in Bindings live, float speed, float dt, out Playback result,bool pendingIdle03=false)
    {
        result=default;
        if(live.Jump.Known){Reset();return false;}
        if (live.Valid)
        {
            result=previous=live.Select(speed>.14f);
            valid=true; age=0;
            return true;
        }
        age+=dt;
        // During the requested swap only, bridge an empty control list from
        // the previous ground idle. Never carry an emote or locomotion clip.
        float budget=pendingIdle03 && previous.Gait==Gait.Idle && !previous.Paw && speed<.05f?.18f:.092f;
        if (!valid || previous.Strafe!=0 || live.Blocked || !(age<=budget && dt>0))
        { Reset(); return false; }
        var phase=previous.Phase+dt/previous.Period;
        previous=previous with { ClipSeconds=Math.Min(previous.Length,previous.ClipSeconds+dt),Phase=previous.Paw || previous.NativeLead ?
            Math.Min(1,phase) : phase-MathF.Floor(phase) };
        result=previous; Held++;
        return true;
    }
}
