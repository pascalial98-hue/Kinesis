using System.Numerics;
using static Kinesis.MotionMath;

namespace Kinesis;

// A stride has two alternating contacts. Offsets are the centres of the
// left contact windows on the equipped Peet mesh (walk, run, sprint).
internal sealed class StrideClock
{
    private bool first,transferring,matchedEntry;
    private float entryEnd,entryOffset;
    private readonly FootfallClock sound=new();
    private float cycle;
    private float trim,trimStart,trimSpan,progress;
    private bool prepared;
    internal bool Prepared=>prepared;
    internal void Prepare(float offset,float age,float until)
    {
        prepared=true;
        trimStart=age;progress=0;
        trimSpan=until-age;
        // Smoothstep peaks at 1.5 times its mean slope. Even while
        // hidden, spend no more than 16 percent of the local loop rate.
        float max=.106f*Rate*trimSpan;
        trim=Math.Clamp(offset,-max,max);
    }
    internal float Phase {get;private set;}
    internal float Rate {get;private set;}
    internal float Cadence=>sound.Tracking?sound.Cadence:Rate;
    internal float PlaybackScale{get;private set;}=1;
    internal static float Centre(Gait gait)=>gait switch
    { Gait.Walk=>1.5f/64, Gait.Run=>.5f/40, Gait.Sprint=>-1f/42, _=>0 };
    internal static (float At,float Phase) PivotContact(Gait gait,Side side)=>(gait,side) switch
    {
        (Gait.Walk,Side.Left)=>(.38642f,.04417f),
        (Gait.Walk,_)=>(.39305f,.54718f),
        (Gait.Sprint,Side.Left)=>(.46643f,.10371f),
        (Gait.Sprint,_)=>(.49426f,.68681f),
        _=>default
    };
    internal void Clear(){sound.Reset();PlaybackScale=1;trim=entryEnd=entryOffset=0;matchedEntry=prepared=transferring=false;cycle=Rate=Phase=0;first=true;}
    internal void Enter(StateKey key,StateKey before,Clip? clip,in FrameInput f,float rate,bool carryBeat=false,bool forward=true,bool preserveEntry=false)
    {
        var g=key.Moving?key.Gait:Gait.Idle;
        trim=0;prepared=false;matchedEntry=preserveEntry;
        entryOffset=0;
        entryEnd=preserveEntry && clip!=null && key.Node is Node.Start or Node.Dash?clip.Duration/rate:0;
        if(!carryBeat)
        {
            sound.Reset();
            transferring=key.Moving && key.Node!=Node.Stride;
        }
        if(key.Node==Node.Stride && before.Moving)return;
        first=true;
        if(!key.Moving)
        {cycle=0;Rate=.5f;return;}
        float p=before.Moving?cycle+Centre(g):f.Binding.Phase;
        Rate=1/g.Period();
        if(key.Node==Node.Pivot && g==Gait.Run)
            p=JogTurn.Entry(key.Side==Side.Left);
        else if(key.Node==Node.Pivot)
        {
            // The source playback multiplier determines time to contact.
            // Only the forward destination has a matching native clock.
            var (at,marker)=PivotContact(g,key.Side);
            if(!forward)Rate*=rate;
            p=marker-clip!.Duration*at/rate*Rate;
        }
        else if(clip!=null && key.Node is Node.Start or Node.Dash or Node.TurnStart)
            p=clip.Out-clip.Duration/rate/g.Period();
        cycle=Frac(p-Centre(g));
    }
    internal void Align(Gait gait,float phase,bool restart=false)
    {
        if(restart)Rate=PlaybackScale/gait.Period();
        cycle=Frac(phase-Centre(gait));first=true;
    }
    internal void Delay(float seconds,Gait gait)=>cycle=Frac(cycle-seconds/gait.Period());
    internal float Tick(Gait g,in FrameInput f,in Trajectory m,StateKey key,float dt,bool sync,float age,bool covered,GaitTransfer slow=default,bool rising=false)
    {
        float speed=g==Gait.Idle?1:Math.Clamp(m.Smoothed/g.Nominal(),.74f,1.11f);
        float normal=1/g.Period();
        // Observe the destination even when the action supplies the whole
        // pose. A newly appearing native lead replaces the old approach
        // loop. Never seek a partly visible stride during that change.
        bool seed=false;
        if(sync && key.Moving && f.Binding.Gait==g && !f.LateralInput && m.Moving &&
           FootfallClock.TryForward(f.Binding,out float outlet))
        {
            // Downshifts and shallow camera turns have no opaque interval.
            // Their first pose is still protected by the entry inertializer.
            bool entry=first && (key.Node==Node.Downshift || key.Mode==PivotMode.Curve);
            float protection=transferring && !covered?1:0;
            if(key.Node==Node.Stride && !f.Binding.NativeLead)
                protection*=1-Ease((age-.52f)/.40f);
            // Keep the contact chosen from the actual landing. Following a
            // newly reset host timeline at +/-24% spoils the next two steps.
            if(matchedEntry)protection=1;
            if(rising)protection=Math.Max(protection,.85f*(1-Ease((age-.28f)/.48f)));
            Rate=sound.Forward(f.Binding,Frac(cycle+Centre(g)),outlet,Rate,dt,covered || entry,protection,out seed,
                first && rising?PlaybackScale:1);
            if(!f.Binding.NativeLead)
                PlaybackScale=Math.Clamp(sound.Cadence*(f.Binding.Length is >.5f and <1.35f?
                    f.Binding.Length:g.Period()),1,1.24f);
            if(slow.Active && covered)
            {
                float native=sound.Cadence;
                float diff=PhaseError(outlet,cycle+Centre(g)+dt*native);
                float span=Math.Max(.13f,(slow.Take!.Duration-slow.Entry-.46f)/slow.Tempo-age);
                float adjust=Math.Clamp(2.5f*diff/span,-.95f*native,.95f*native);
                cycle=Frac(cycle+adjust*dt);
                Rate=native;
                seed=false;
            }
            if(entryEnd>0)
            {
                // Set aside half the blend's extra travel while the loop
                // is hidden. The ramp can then meet the measured cadence
                // without first slowing down or overshooting.
                const float span=.20f;
                float bias=Math.Clamp(sound.Cadence-normal,-.30f*normal,.30f*normal);
                if(covered)
                {
                    float offset=-bias*(span+dt)*.5f;
                    cycle=Frac(cycle+offset-entryOffset);
                    entryOffset=offset;
                }
                seed=false;Rate=normal+bias*Ease(1-(entryEnd-age)/span);
            }
            if(seed)cycle=Frac(outlet-Centre(g));
        }
        else
        {
            sound.Reset();
            if(key.Node!=Node.Pivot)
            {
                float target=key.Node==Node.Stride?normal*(.55f+.45f*speed):normal;
                Rate+=(target-Rate)*Damp(dt,.099f);
            }
        }
        if((!first || slow.Active) && !seed)cycle=Frac(cycle+Rate*dt);
        if(trim!=0)
        {
            float fraction=Ease((age-trimStart)/trimSpan);
            cycle=Frac(cycle+(fraction-progress)*trim);
            progress=fraction;
            if(progress>=1)trim=0;
        }
        first=false;
        return Phase=Frac(cycle+Centre(g));
    }
}

internal sealed class BlendTree(MotionBank bank)
{
    private float lateral,grade,ratio,previousHeading;
    private bool hasCourse;
    private Gait dominant;
    internal void Clear(){hasCourse=false;lateral=grade=ratio=0;dominant=Gait.Idle;}

    internal Side SelectSide(Demand d,StateKey prior,float phase,in Trajectory m,PlantHint foot)
    {
        if(d.Mode==PivotMode.Curve)return d.Arc>0?Side.Left:Side.Right;
        if(d.Mode is PivotMode.Stationary or PivotMode.Departure && Math.Abs(d.Arc)<3.08f)
            return d.Arc>0?Side.Left:Side.Right;
        if(d.Mode==PivotMode.Keys)
        {
            if(m.CameraAligned && Math.Abs(m.CameraDelta)>.075f)
                return m.CameraDelta>0?Side.Right:Side.Left;
            if(d.Gait==Gait.Sprint && foot.CatchSide is 0 or 1)return foot.CatchSide==0?Side.Left:Side.Right;
            if(foot.Usable)
            {
                bool left=foot.Side==0;
                if(d.Gait==Gait.Walk && foot.HeelZ>.075f)left=!left;
                return left?Side.Left:Side.Right;
            }
        }
        Clip? Pick(Side s)=>d.Node switch
        {
            Node.Pivot=>bank.Turns.Get(d.Gait==Gait.Run?ActionKey.RunPivot:d.Gait==Gait.Walk?ActionKey.WalkPivot:ActionKey.SprintPivot,s).Clip,
            Node.Dash=>bank.Turns.Get(ActionKey.Dash,s).Clip,
            Node.Brake=>bank.Pair(d.Gait,Gait.Idle,s),
            Node.Downshift=>bank.Pair(prior.Gait,d.Gait,s),
            Node.Start=>bank.Pair(Gait.Idle,d.Gait,s),
            _=>null
        };
        var r=Pick(Side.Right);
        if(r==null)return foot.Usable && foot.Side==0?Side.Left:Side.Right;
        var l=Pick(Side.Left)!;
        float Score(Clip c)=>Math.Abs(PhaseError(phase,c.In));
        return Score(l)<Score(r)?Side.Left:Side.Right;
    }

    private StridePose Base(Gait g,float phase,float rate,float cadence,in Trajectory m,in FrameInput f,StateKey key,MotionProfile pack,in FacingBlend steering,Layers mask)
    {
        float dt=f.Dt;
        var node=key.Node;
        if(g==Gait.Idle)
        {
            Clear();
            return new(new(bank.Cycle(g),phase*2,1,true),default,0,default,phase,rate,1);
        }
        bool moving=node==Node.Stride;
        float speed=m.Smoothed;
        // Keep a buffed run in its authored gait. The extra speed is
        // already paid for by the observed cycle frequency.
        if(pack==MotionProfile.Authored && moving && f.Binding.Strafe==0 && f.Binding.Gait==g)
            speed/=Math.Clamp(cadence*g.Period(),1,1.65f);
        float target=g switch
        {
            Gait.Walk=>Ease((speed-2.6f)/3.4f),
            Gait.Run=>speed>6.25f?Ease((speed-6.25f)/1.52f):-Ease((5.65f-speed)/3.25f),
            _=>-Ease((7.42f-speed)/1.59f)
        };
        if(dominant!=g){ratio=0;dominant=g;}
        // Preserve the selected gait at low speed, e.g. leaning into a wall.
        ratio+=(moving?.86f*target-ratio:-ratio)*Damp(dt,.105f);
        // The 2.2 curve bank followed the actual course. Use one 100 ms
        // filter on its signed derivative, independent of the predictor.
        // A yaw snap, a standing camera drag and a strafe are not bends.
        bool tracking=(node is Node.Stride or Node.Start or Node.Dash or Node.Downshift) &&
            m.Speed>.8f && f.Binding.Gait==g && !f.Binding.NativeLead &&
            Math.Abs(f.Binding.Strafe)<.02f && MathF.Cos(m.Heading-f.Facing)>.6f;
        float change=Wrap(m.Heading-previousHeading);
        float turn=tracking && hasCourse && Math.Abs(change)<.58f ?
            Math.Clamp(change/(dt*2.55f),-1,1):0;
        if(steering.Active)
            turn=Math.Clamp(steering.Speed/3.8f,-1,1)*steering.Authority;
        previousHeading=m.Heading;hasCourse=tracking;
        if(key.Turning)lateral=0;
        lateral+=(turn-lateral)*Damp(dt,.10f);
        grade+=(m.Slope-grade)*Damp(dt,.12f);
        float arc=Math.Max(0,Math.Abs(lateral)-.025f)*.74f;
        float slope=Math.Abs(grade)*.45f*(1-arc);
        var directions=bank.Directions;
        var curves=new DirectionPose(arc>.001f?directions.Bend(g,lateral):null,
            slope>.001f?directions.Grade(g,grade):null,arc,slope,
            arc>.001f && moving && pack.FromLive(key)?directions.Bend(g,-lateral):null,
            f.Binding.Phase);
        Take Cycle(Gait mode)
        {
            var c=bank.Cycle(mode);
            return new(c,Frac(phase-StrideClock.Centre(g)+StrideClock.Centre(mode))*c.Duration,
                rate*c.Duration,true);
        }
        var other=(Gait)Math.Clamp((int)g+Math.Sign(ratio),1,3);
        float share=Math.Abs(ratio);
        float speedOfCycle=g.Nominal()+(other.Nominal()-g.Nominal())*share;
        // Apply the measured stride in step with the leg layer, so the
        // planted foot doesn't change reach on the first Stride tick.
        bool firstStep=bank.Kit.Rossi && node==Node.Start && g==Gait.Walk;
        float stretch=moving || firstStep?Math.Clamp(m.Smoothed/(speedOfCycle*Math.Clamp(cadence*g.Period(),.75f,1.3f)),.85f,1.12f):1;
        if(firstStep)stretch=float.Lerp(1,stretch,1-mask.Legs);
        return new(Cycle(g),share>.0001f?Cycle(other):default,share,curves,phase,rate,stretch);
    }

    internal static float LaunchLag(float age)=>.074f*Ease(age/.128f)*(1-Ease((age-.21f)/.41f));

    // Sampling and cadence share one mask, including warped pivot time.
    internal static Layers ActionMask(StateKey key,float duration,float clock,float sourceRate,float depth,bool forward,bool rossi=false)
    {
        float left=Math.Max(0,duration-clock);
        if(rossi && key.Node is Node.Start or Node.Dash)
            return RossiBlend.Entry(key,duration,clock);
        switch(key.Node)
        {
            case Node.Pivot:
                float at=StrideClock.PivotContact(key.Gait,key.Side).At;
                float amount=key.Gait==Gait.Run?JogTurn.Influence(clock):Ease(left/(duration*(1-at)));
                // Keep the anchor through take-off. In a walk the second
                // cross-step belongs entirely to the incoming gait. At a
                // sprint the authored push-off must finish first.
                float leg=!forward?amount:key.Gait switch{
                    Gait.Walk=>1-Ease((clock-duration*at)/(sourceRate*.210f)),
                    Gait.Sprint=>Ease(left/(duration*(1-at)*.60f)),
                    _=>amount
                };
                return new(amount*depth,leg*(.32f+.68f*depth),amount*depth);
            case Node.TurnStand:
            case Node.TurnStart:
                float face=Ease(left/(sourceRate*.265f));
                return new(face,face,face);
            case Node.Dash:return new(Ease(left/.30f),Ease(left/.37f),Ease(left/.28f));
            case Node.Start:return new(Ease(left/.32f),Ease(left/.385f),Ease(left/.28f));
            case Node.Downshift:
                float slow=.82f*Ease(left/.37f);
                return new(slow,.30f*slow,slow);
            default:return Layers.Full;
        }
    }

    internal PoseTree Evaluate(StateKey key,Clip? clip,float clock,float age,float sourceRate,
        float phase,float phaseRate,float cadence,in Trajectory m,in FrameInput f,in Settings opt,float join,
        float earlyJoin,Layers mask,bool external,in FacingBlend steering)
    {
        var g=key.Moving?key.Gait:Gait.Idle;
        var basis=Base(g,phase,phaseRate,cadence,m,f,key,opt.Profile??MotionProfile.Authored,steering,mask);
        if(clip==null)return new(basis,default,default,join);
        float t=clock,d=clip.Duration;
        float left=Math.Max(0,d-t);
        bool loop=false;
        StepTiming timing=default;
        switch(key.Node)
        {
            case Node.PawIntro:
            case Node.Story:
                if(external)t=f.Binding.ClipSeconds;
                break;
            case Node.PawHold:loop=true;break;
            case Node.Dash:
                // Keep the same timing for pose look-ahead and GPose.
                if(bank.Kit.Rossi)
                {
                    if(clip.From!=Gait.Idle)timing=new(.09f,.21f,.41f);
                }
                else t=Math.Max(0,clock-LaunchLag(age));
                break;
            case Node.Brake:
                bool fast=key.Gait==Gait.Sprint;
                if(fast)
                {
                    // Brake ends in a paw pose. Never fade the torso to
                    // standing or to the external pose's introductory jump.
                    t=Footwork.SprintStop(t);
                }
                else
                {
                    float brake=Ease(left/.265f);
                    if(!opt.LongRecovery && earlyJoin>=0)
                        brake*=1-Ease((age-earlyJoin)/.26f);
                    mask=new(brake,brake,brake);
                }
                break;
        }
        return new(basis,new(clip,loop?t:Math.Min(t,d),sourceRate,loop),mask,join,Timing:timing);
    }
}
