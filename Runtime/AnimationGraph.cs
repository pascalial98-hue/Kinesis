using static Kinesis.MotionMath;
namespace Kinesis;

// One hierarchical state machine. Every request passes through Decide, and
// only Enter can advance the transition serial or start a new clip. The pose
// sampler, stride clock, camera logic and IK solver cannot trigger actions.
internal sealed class AnimationGraph(MotionBank bank,Random? skipRandom=null)
{
    private readonly IntentTracker intent=new();
    private readonly SkipClock? skips=bank.Skips is {} phrases?new(phrases,skipRandom):null;
    private readonly ThunderClock? thunder=bank.Thunder is {} lightning?new(lightning):null;
    private readonly StaffClock? glide=bank.Staff is {} tracks?new(tracks):null;
    private readonly StrideClock stride=new();
    private GaitTransfer slow;
    private StepRelease jumpExit;
    private bool rising,matchJog,fromHop;
    private bool? oppositeLanding;
    private float approachRate;
    private float walkPhase,walkRate,runFade;
    private readonly JumpPath jump=new(bank.Jumps);
    private readonly BodyWarp warp=new();
    private DirectionalFacing facing;
    internal readonly PhaseSearch Search=new(bank);
    private const float MinBrakeTravel=.084f;
    private bool lateralLast,sideApproach,adaptive;
    private int lateralSign;
    private StrideKey sidePivot,turnKey;
    private float torsoLean;
    private readonly MotionCursor cursor=new();
    private readonly SourceMixer sources=new(bank.SideSteps);
    private readonly BlendTree tree=new(bank);
    private StateKey key;
    private Change reason;
    private int sequence,cycle;
    private double performanceTime;
    private Clip? action,brakeLead;
    private float brakingFrom,lead;
    private TurnClip? pivot;
    private float age,sourceRate,clock,length,join,stationary,movingFor,earlyJoin,curve,depth;
    private bool skipJump,demo,externalPaw,metered,fullTurn,shortStop;
    private float entryGain,observedSpeed;
    private Gait preview;
    private Side previewSide;
    internal int Transitions {get;private set;}
    internal int Pivots {get;private set;}
    internal float ThunderGap=>thunder?.PendingSeconds??0;
    internal int Sprints {get;private set;}
    internal int Stops {get;private set;}
    internal int Interrupts {get;private set;}
    internal StateKey Current=>key;
    internal bool Test(Gait requested,Side side)
    {
        if(key.Node!=Node.Idle || requested is <Gait.Walk or >Gait.Sprint || stationary<.16f)return false;
        preview=requested;previewSide=side;return true;
    }

    internal void Clear()
    {
        skips?.Clear();glide?.Clear();thunder?.Clear();jump.Clear();facing=default;cycle=0;performanceTime=0;
        turnKey=sidePivot=StrideKey.None;lateralSign=0;lateralLast=sideApproach=adaptive=false;torsoLean=0;intent.Clear();warp.Clear();cursor.Clear();sources.Clear();stride.Clear();tree.Clear();
        key=default;action=brakeLead=null;pivot=null;reason=Change.None;
        slow=default;jumpExit=default;rising=matchJog=fromHop=false;oppositeLanding=null;
        approachRate=walkPhase=walkRate=runFade=0;
        lead=brakingFrom=0;
        age=clock=stationary=movingFor=observedSpeed=0;preview=Gait.Idle;
        metered=fullTurn=demo=skipJump=externalPaw=shortStop=false;
    }

    internal AnimationFrame Tick(in FrameInput f,Settings opt,PlantHint foot)
    {
        var frame=TickGround(f,opt,foot);
        if(skips!=null)
        {
            var skip=skips.Tick(frame,opt);
            if(skip.Active)frame=frame with {Tree=frame.Tree with {Skip=skip}};
        }
        if(glide==null && thunder==null)return frame;
        if(!frame.Active || frame.State.Group==Branch.Jump || f.Jump.Known ||
            !opt.Transitions || (opt.Profile??MotionProfile.Authored)!=MotionProfile.Authored)
        {
            glide?.Clear();thunder?.Clear();
            return frame;
        }
        return frame with {Aerial=thunder!=null?thunder.Advance(frame,opt.ThunderEnabled):glide!.Advance(frame)};
    }

    private AnimationFrame TickGround(in FrameInput f,Settings opt,PlantHint foot)
    {
        var profile=opt.Profile??MotionProfile.Authored;
        if(profile.StockOnly)opt=opt with{Transitions=false,Turns=false,AutoPaw=false};
        float inertia=profile.Live==0 && opt.Transitions && float.IsFinite(opt.BodyInertia)
            ?Math.Clamp(opt.BodyInertia*profile.Inertia,0,1.35f):0;
        bool useJump=opt.JumpMotion && opt.Transitions && profile==MotionProfile.Authored;
        if(!useJump && (f.Jump.Known || key.Group==Branch.Jump)){Clear();return default;}
        if(f.Binding.Paw && (!opt.Theatre || (f.Binding.PawLoop &&
           Math.Abs(f.Binding.Length-bank.Theatre.Story.Duration)>.004f)))
        { Clear();return default; }
        if(!intent.Observe(f,opt,key,out var m))
        {
            if(key.Node!=Node.Off)Clear();
            return default;
        }
        float dt=f.Dt;
        age+=dt;
        var jumpEdge=jump.Request(key,f,m,foot,stride.Phase,age);
        if(jumpEdge.Node is Node.Takeoff or Node.Land or Node.Fall ||
           key.Group==Branch.Jump && !jumpEdge.Requested)
        {
            if(jumpEdge.Requested)
            {
                adaptive=opt.Adaptive;
                Enter(jumpEdge,f,opt,m,foot);
            }
            stationary=movingFor=observedSpeed=0;
            lateralLast=sideApproach=skipJump=false;lateralSign=0;torsoLean=0;
            preview=Gait.Idle;
            return jump.Sample(key,reason,age,f,m,opt,adaptive) with {BodyInertia=inertia};
        }
        stationary=(m.Moving || thunder?.Active==true || opt.BuiltInIdle && f.Input!=StrideKey.None)?0:Math.Min(120,stationary+dt);
        // The outgoing binding can disappear before motion reaches zero.
        // Only actual forward travel qualifies for a forward stop. Keep
        // the last approach through the idle / strafe crossfade.
        bool side=f.LateralInput || m.SideGait!=Gait.Idle || Math.Abs(f.Binding.Strafe)>.58f ||
            f.Binding.Strafe!=0 && f.Input==StrideKey.None && m.Moving &&
            MathF.Cos(m.Heading-f.Facing)<.6f;
        // During a brake, count only uninterrupted *new* travel. The last
        // retained step can arrive after the ground callback has ended.
        // It must not count as the approach for a subsequent restart.
        if(key.Node==Node.Brake && (f.Travel.Stop || !m.Moving || f.Binding.Gait==Gait.Idle))
            movingFor=0;
        else if(side && (m.Moving || key.Moving))
        {
            sideApproach=true;
            movingFor=0;
        }
        else if(m.Moving && f.Binding.Gait!=Gait.Idle)
        {
            if(!sideApproach || MathF.Cos(m.Heading-f.Facing)>.6f)
            {
                movingFor=Math.Min(5,movingFor+dt);
                observedSpeed=m.Smoothed;
                if(movingFor>=MinBrakeTravel)sideApproach=false;
            }
            else movingFor=0;
        }
        if(key.Node==Node.Brake && f.Binding.Paw && earlyJoin<0)earlyJoin=age;
        if(key.Mode==PivotMode.Curve && age<.24f)
        {
            curve=warp.ExtendCurve(curve,m);
            depth=CourseGesture.Depth(curve);
        }
        // The graph owns clip selection and time. The ground adapter reports
        // displacement, never chooses or starts a clip. Both callback orders
        // are possible, so latch contact matching across the end of the pulse.
        if(opt.BuiltInIdle && key.Node==Node.Story)
        {
            // Shared 03 can pause or enter halfway through its native loop.
            // Use the same cursor for the round counter and the sampled pose.
            if(externalPaw && f.Binding.PawLoop)
            {
                if(performanceTime-f.Binding.ClipSeconds>length*.5f)cycle++;
                performanceTime=age=f.Binding.ClipSeconds;
            }
            else
            {
                // An ordinary short game idle can wrap dozens of times
                // without resetting the local show or its events.
                performanceTime+=dt;
                if(performanceTime>=length)
                {
                    performanceTime-=length;
                    cycle++;
                    age=(float)performanceTime;
                }
            }
            clock=(float)performanceTime;
        }
        else clock+=dt*sourceRate;
        if(key.Node==Node.Pivot && !metered && !f.Travel.Pivot)
            clock=warp.MatchDistance(key,m,clock,age,sourceRate,dt);
        var next=jumpEdge.Requested?jumpEdge:Decide(f,opt,m);
        // Absorb the ground brake under the landing. Releasing the overlay
        // into the tail of a longer sprint brake would cause a second stop.
        if(next.Node==Node.Brake && thunder?.OwnsBrake==true)
            next=new(Node.Idle,Gait.Idle,Change.Settle);
        // A UI comparison request must never tear down a blend mid-step.
        if(next.Requested || !opt.Transitions)adaptive=opt.Adaptive && opt.Transitions && !profile.StockOnly;
        if(!adaptive && foot.Body.Pose.Ready)foot=foot with {Body=default};
        if(next.Requested)
        {
            float overrun=key.Node==Node.PawIntro && next.Node==Node.Story?Math.Max(0,clock-length):0;
            Enter(next,f,opt,m,foot);
            if(opt.BuiltInIdle && next.Node==Node.Story)
            {
                    clock=age=f.Binding.PawLoop?f.Binding.ClipSeconds:overrun;
                    performanceTime=clock;
                cycle=1;
            }
            else cycle=0;
        }
        if((key.Node==Node.Brake && f.Travel.Stop || key.Mode==PivotMode.Keys && f.Travel.Pivot)
           && f.Travel.Gait==key.Gait)
        {
            if(!metered && f.Travel.Pivot && f.Travel.Envelope.Lead>0 && key.Gait==Gait.Sprint)
            {
                lead=f.Travel.Envelope.Lead;
                length+=lead;
                stride.Delay(lead,key.Gait);
            }
            metered=true;fullTurn=f.Travel.Full;
            // Time follows support transfer. Measured shortfall can delay
            // the contact slightly, but never freezes the animation or
            // requests more travel. Catch up only in *pose* time.
            float target=Footwork.ContactTime(f.Travel);
            float d=Math.Clamp(target-age,-.28f*dt,.34f*dt);
            if(age>0 && Math.Abs(target-age)<.105f)age+=d;
            clock=age*sourceRate;
        }
        float turnClock=key.Mode==PivotMode.Curve && key.Gait==Gait.Sprint?warp.TurnClock(age,dt):clock;
        var root=pivot!=null?cursor.Read(pivot,key,f,turnClock,lead,metered,!metered || fullTurn):default;
        float sampleClock=root.Valid?root.Time:clock;
        preview=Gait.Idle;
        var gait=key.Moving?key.Gait:Gait.Idle;
        var plan=MotionPlan.Predict(m,f,warp.Entry);
        bool wasLateral=lateralLast;
        lateralLast=f.LateralInput || Math.Abs(f.Binding.Strafe)>.58f;
        if(Math.Abs(f.Binding.Strafe)>.42f)lateralSign=Math.Sign(f.Binding.Strafe);
        else if(!lateralLast)lateralSign=0;
        bool lateral=f.LateralInput || Math.Abs(f.Binding.Strafe)>.02f;
        if(jumpExit.Active && next.Cause==Change.Recover)
        {
            var src=jumpExit.Source;
            stride.Align(gait,Frac(src.Clip!.Out-(src.Clip.Duration-src.Seconds)/gait.Period()));
        }
        else if(key.Node==Node.Stride && !profile.FromLive(key) && next.Requested &&
           next.Cause is Change.Resume or Change.Shift or Change.Recover)
        {
            Search.Prepare(profile);
            float beat=profile==MotionProfile.Authored && f.Binding.Strafe==0 && !f.Binding.NativeLead
                ?FootfallClock.Target(f.Binding):float.NaN;
            float bias=!adaptive?0:wasLateral?1f:next.Cause==Change.Resume?.15f:next.Cause==Change.Recover?.85f:.6f;
            if(rising && float.IsFinite(beat))
            {
                // Place the incoming run while the old walk still has
                // full weight. Never rewind the visible walking cycle.
                float gap=PhaseError(stride.Phase+16/40f-19/64f,beat);
                float mismatch=Ease((Math.Abs(gap)-.08f)/.08f);
                float late=Ease((-gap-.30f)/.15f);
                float advance=mismatch*(gap>0?.055f:float.Lerp(-.088f,-.13f,late));
                runFade=gap>0?.205f+.118f*Ease((gap-.10f)/.09f):.205f+.023f*late;
                runFade/=stride.PlaybackScale;
                stride.Align(gait,beat+advance,true);
            }
            else
            {
                float match=Search.Select(gait,foot,stride.Phase,plan,beat,bias);
                if(match!=stride.Phase)stride.Align(gait,match);
            }
        }
        // A true move_b reversal hands back to a lateral source, while
        // facing A/D uses the same forward clock as W/S.
        bool forward=profile==MotionProfile.Authored && !sidePivot.SideKey();
        var mask=action==null?default:BlendTree.ActionMask(key,action.Duration,sampleClock,sourceRate,depth,forward,bank.Kit.Rossi);
        if(slow.Active)
        {
            sampleClock=clock*slow.Tempo+slow.Entry;
            mask=GaitTransfer.Mask(slow.Take!.Duration-sampleClock);
        }
        var phase=stride.Tick(gait,f,m,key,dt,forward,age,mask==Layers.Full,slow,rising);
        if(matchJog && key.Mode==PivotMode.Curve)
            mask=mask with {Legs=JogTurn.Influence(sampleClock)};
        if(matchJog && oppositeLanding==null && sampleClock>=.075f &&
            (key.Mode==PivotMode.Curve || f.Binding.NativeLead || sampleClock>=.124f))
        {
            float expected=JogTurn.Entry(key.Side==Side.Left)+.565f/Gait.Run.Period();
            float forecast=phase+approachRate*(.565f-sampleClock);
            oppositeLanding=Math.Abs(PhaseError(forecast,expected))>.26f;
        }
        // The start is still at full weight here. Align the loop under it
        // once. A moving strafe, external performance or a turn has its own
        // phase authority and cannot be sought by this preparation pass.
        if(adaptive && !bank.Kit.Rossi && !stride.Prepared && action!=null &&
           key.Node is Node.Dash or Node.Start && !lateral && age>=.045f &&
           profile==MotionProfile.Authored && m.Moving && f.Binding.Gait==gait &&
           !f.Binding.NativeLead && !f.Binding.Paw && !f.Travel.Active)
        {
            float maskedUntil=length-(key.Node==Node.Dash?.37f:.385f)-.039f;
            if(maskedUntil>age+.13f)
            {
                Search.Prepare(profile);
                float delta=Search.Destination(action,gait,phase,stride.Rate,age,
                    FootfallClock.Target(f.Binding),key.Node==Node.Dash);
                stride.Prepare(delta,age,maskedUntil);
            }
        }
        float sampleRate=key.Node==Node.Pivot && key.Gait==Gait.Sprint && key.Mode==PivotMode.Keys && sampleClock<=0?0:sourceRate;
        var steering=facing.Advance(key,f,m,warp.Visible,opt.Transitions && profile==MotionProfile.Authored);
        if(slow.Active)sampleRate=slow.Tempo;
        var pose=tree.Evaluate(key,action,sampleClock,age,sampleRate,phase,stride.Rate,stride.Cadence,
            m,f,opt,join,earlyJoin,mask,externalPaw,steering);
        if(slow.Timing.Delay>0)pose=pose with {Timing=slow.Timing};
        if(matchJog && oppositeLanding==true)
        {
            var catchClip=bank.Turns.Get(ActionKey.RunPivot,key.Side==Side.Left?Side.Right:Side.Left).Clip;
            pose=pose with {Landing=new(catchClip,sampleClock,1),
                LandingMix=JogTurn.LandingWeight(key.Mode,sampleClock)};
        }
        if(jumpExit.Active && age<jumpExit.Span)
        {
            var src=jumpExit.Source;
            pose=pose with {WalkOff=jumpExit with {Age=age,Source=src with {Seconds=src.Seconds+age*src.Rate}}};
        }
        if(rising && age<runFade)
        {
            var step=bank.Cycle(Gait.Walk);
            var from=new Take(step,Frac(walkPhase+age*walkRate)*step.Duration,walkRate*step.Duration,true);
            pose=pose with {WalkOff=new(from,age,runFade)};
        }
        if(lead>0 && brakeLead!=null && age<lead+.072f)
        {
            // Match the old loaded foot through a short stop-to-turn
            // crossfade, not a held first frame or an extra graph edge.
            float start=lead-.046f;
            float weight=1-Ease((age-start)/.118f);
            float brakeTime=Footwork.SprintStop(brakingFrom+age);
            pose=pose with {BrakeLead=new(brakeLead,brakeTime,1),BrakeWeight=weight};
        }
        bool straight=f.Input==StrideKey.Forward || f.Input is StrideKey.None or StrideKey.Other &&
            !f.Travel.Active && m.Moving && MathF.Cos(m.Heading-f.RigYaw)>.88f;
        // Only a real move_b approach needs a hand-back to a lateral loop.
        // A/D with a facing binding goes through the very same path as W/S.
        float rejoin=sidePivot.SideKey()?Unit((sampleClock/(length-lead)-.61f)/.34f):0;
        pose=sources.Bind(profile,pose,key,f,foot,adaptive,straight,rejoin) with { Root=root };
        var placement=warp.Evaluate(key,m,f,opt,root,age,depth,pose.Basis.Stretch,metered,lead,rejoin,steering);
        if(pose.Sources.Live==1)placement=placement with {Heading=f.RigYaw,Authority=0,WeightShift=default,Stride=1};
        float aim=0;
        if(key.Node==Node.Stride && !lateral)
            aim=steering.Active ? .78f*steering.Bank : plan.Bend*Ease(m.Smoothed/4.8f);
        // The profile gain controls the anticipatory spine contribution.
        // The direction clips already contain their own weight transfer.
        torsoLean+=Damp(dt,.094f)*(aim*.205f*profile.Lean-torsoLean);
        if(aim==0 && Math.Abs(torsoLean)<.00001f)torsoLean=0;
        if(key.Node==Node.Stride)
            placement=placement with {Lean=torsoLean,Look=placement.Look+(steering.Active?0:.10f*aim*profile.Lean)};
        else if(key.Group==Branch.Travelling)placement=placement with {Lean=torsoLean};
        return new(key,reason,age,pose,placement,f,m,curve,depth,opt.Secondary,plan,profile.Inertia,warp.SweepDelay,
            adaptive,inertia,cycle,GaitChange:slow.Active || matchJog || (rising || fromHop) && age<.5f);
    }

    // Safety / jump vetoes are handled before this table.
    // Within it, an explicit new direction outranks a pending landing.
    // A clip cannot launch another clip in a separate update pass.
    private Demand Decide(in FrameInput f,in Settings opt,in Trajectory m)
    {
        var p=f.Binding;
        var g=p.Gait;
        bool held=f.Input.Direction();
        bool turns=opt.Transitions && opt.Turns;
        bool coast=f.Travel.Stop && f.Input==StrideKey.None && opt.Transitions;
        bool observed=m.Moving && g!=Gait.Idle && !p.Paw && !coast;
        // A late displacement with an outgoing loop isn't a fresh stride.
        // Require a confirmed approach *before* this sample only when
        // no direction was requested. Keys and auto-run win immediately.
        if(observed && key.Node==Node.Brake && !demo && f.Input==StrideKey.None && !f.AutoRun &&
           p.Strafe==0 && movingFor-f.Dt<MinBrakeTravel)
            observed=false;
        bool stopping=key.Moving && !m.Moving &&
            (f.Input==StrideKey.None && m.StillFor>=.029f ||
             f.Input.Chord() && m.StillFor>=.22f ||
             held && m.StillFor>=.20f && (!key.Turning || age>=.45f));
        // A side binding is normally dominant for A/D. During a committed
        // reversal its loop must not replace the pivot on the next sample.
        // Keep the same action even when move_b reports Run during Sprint.
        if(sidePivot.SideKey())
        {
            bool heldSide=f.Input==sidePivot && !f.AutoRun && !p.Paw;
            bool compatible=g==Gait.Idle || SideApproach.Compatible(key.Gait,g);
            bool stalled=!m.Moving && m.StillFor>=.18f && !f.Travel.Pivot;
            if(heldSide && compatible && turns && !stalled && clock<length)return default;
            if(p.Paw)return Performance(p);
            if(g==Gait.Idle || stalled || f.Input==StrideKey.None && !m.Moving)
                return new(Node.Idle,Gait.Idle,Change.LateralStop);
            return new(Node.Stride,g,heldSide && clock>=length?Change.Finish:
                f.Input.SideKey() || f.LateralInput?Change.Lateral:Change.Resume);
        }
        if(turns && m.Cross && (key.Moving || key.Node==Node.Idle && age<.20f))
            return new(Node.Pivot,m.ApproachGait,Change.Reverse,PivotMode.Keys,MathF.PI,
                Wrap(m.Approach-m.PreviousRig)>0?Side.Right:Side.Left);
        if(turnKey.Single() && held && (f.Input.Diagonal() || turnKey.SideKey()!=f.Input.SideKey()) && !p.Paw)
            return g==Gait.Idle?new(Node.Idle,Gait.Idle,Change.Settle):new(Node.Stride,g,Change.Resume);
        // Once stopped, a fading A/D loop must not re-enter Stride.
        // Let the ordinary pose inertializer join the last lateral pose
        // to idle or to the current external 03 sample.
        // The live run slot may already be idle on the first still frame.
        // Cut before sampling that slot, including the last coasting callback.
        if(sideApproach && key.Node==Node.Stride && f.Input is StrideKey.None or StrideKey.SideBoth &&
           (!m.Moving || g==Gait.Idle && !p.Paw))
            return p.Paw?Performance(p):new(Node.Idle,Gait.Idle,Change.LateralStop);
        // Rejoin at the first forward-dominant sample. There is still time
        // to crossfade underneath the live legs while their weight falls.
        if(lateralLast && held && observed && Math.Abs(p.Strafe)<=.58f &&
           key.Node==Node.Stride && key.Gait==g && !(opt.Profile??MotionProfile.Authored).FromLive(key))
            return new(Node.Stride,g,Change.Resume);
        if(!p.Paw && g!=Gait.Idle && (f.LateralInput || p.Strafe!=0 && (m.Moving || held || key.Moving)))
            return key.Node!=Node.Stride || key.Gait!=g || p.Strafe*lateralSign<-.42f
                ?new(Node.Stride,g,Change.Lateral):default;
        if(key.Node==Node.Off)
        {
            if(observed)return new(Node.Stride,g,Change.Acquire);
            if(p.Paw)return Performance(p);
            return new(Node.Idle,Gait.Idle,Change.Acquire);
        }
        if(!opt.Transitions && (key.Turning || key.Node is Node.Brake or Node.Dash or Node.Downshift or Node.Start))
            return observed?new(Node.Stride,g,Change.Disable):new(Node.Idle,Gait.Idle,Change.Disable);
        if(key.Turning && (!turns || key.Mode==PivotMode.Curve && !opt.CameraTurns))
            return observed?new(Node.Stride,g,Change.Disable):new(Node.Idle,Gait.Idle,Change.Disable);
        if(coast && key.Moving && (f.Travel.Gait==Gait.Sprint || bank.Kit.Rossi && f.Travel.Gait==Gait.Walk && key.Gait==Gait.Walk))
            return new(Node.Brake,f.Travel.Gait,Change.Release);
        if(turns && f.Travel.Pivot && key.Mode!=PivotMode.Keys && held &&
           (key.Moving || key.Node==Node.Brake && age<.215f || key.Node==Node.Idle && age<.20f))
            return new(Node.Pivot,f.Travel.Gait,Change.Reverse,PivotMode.Keys,MathF.PI);
        if(turns && m.Reverse && (key.Moving || key.Node==Node.Brake && age<.215f ||
           key.Node==Node.Idle && age<.20f))
            return new(Node.Pivot,m.ApproachGait,Change.Reverse,PivotMode.Keys,MathF.PI);
        if(turns && opt.CameraTurns && !key.Turning && key.Moving && observed && m.Sweep!=0)
            return new(Node.Pivot,g,Change.Sweep,PivotMode.Curve,m.Sweep);
        if(stopping || key.Moving && p.Paw && !m.Moving && !held && !f.Input.Chord())
        {
            if(opt.Transitions && movingFor>=(key.Turning?.036f:MinBrakeTravel))
                return new(Node.Brake,key.Gait,Change.Release);
            return p.Paw?Performance(p):new(Node.Idle,Gait.Idle,Change.Settle);
        }
        if(key.Moving)
        {
            if(key.Node==Node.Pivot && f.Travel.Pivot && key.Gait==f.Travel.Gait &&
               age<length/sourceRate)return default;
            if(observed && g!=key.Gait)
            {
                if(key.Node==Node.Pivot && age<.12f && g==Gait.Walk && key.Gait==Gait.Sprint)
                    return default;
                if(opt.Transitions && (int)key.Gait==(int)g+1)
                    return new(Node.Downshift,g,Change.Shift);
                if(opt.Transitions && opt.Dash && g==Gait.Sprint && !key.Turning)
                    return new(Node.Dash,g,Change.Accelerate);
                return new(Node.Stride,g,Change.Shift);
            }
            if(key.Node==Node.Dash && !opt.Dash)return new(Node.Stride,key.Gait,Change.Disable);
            if(key.Node!=Node.Stride && clock>=length)
                return new(Node.Stride,key.Gait,Change.Finish);
            return default;
        }
        if(observed)
        {
            // Only a brief break in locomotion should rejoin the loop.
            // A key often dismisses the show one frame before the game
            // supplies a moving binding. That idle frame is still rest.
            if(!opt.Transitions || key.Node==Node.Brake && age<.54f ||
               key.Node==Node.Idle && age<.08f && shortStop)
                return new(Node.Stride,g,Change.Resume);
            float delta=Wrap(m.Heading-(key.Node==Node.TurnStand?warp.Visible:m.PreviousRig));
            if(turns && g is Gait.Walk or Gait.Sprint && Math.Abs(delta)>2.48f)
                return new(Node.TurnStart,g,Change.Face,PivotMode.Departure,delta);
            return new(g==Gait.Sprint && opt.Dash?Node.Dash:Node.Start,g,Change.Accelerate);
        }
        if(key.Node==Node.Brake)
        {
            // A real shared 03 has already started. Its body must not wait
            // for a long walk recovery or skip the jump after sprinting.
            if(opt.BuiltInIdle && p.Paw)
            {
                skipJump=false;
                return Performance(p);
            }
            if(demo && (held || m.Moving || p.Paw))
                return p.Paw?Performance(p):new(Node.Idle,Gait.Idle,Change.Resume);
            bool sprint=key.Gait==Gait.Sprint;
            bool shortRecovery=!sprint && !opt.LongRecovery && earlyJoin>=0 && age-earlyJoin>=.26f;
            if(clock<length && !shortRecovery)return default;
            if(demo)return new(Node.Idle,Gait.Idle,Change.Finish);
            if(p.PawLoop)return Performance(p);
            // Gilberta's brake recovers to her standing pose. She enters
            // repose only after the normal delay, never via the paw shortcut.
            if(sprint && bank.Kit.Rest==RestStyle.Repose)return new(Node.Idle,Gait.Idle,Change.Finish);
            if(sprint && opt.BuiltInIdle)
                return new(opt.AutoPaw?Node.Story:Node.Idle,Gait.Idle,Change.SkipJump);
            if(sprint)return new(Node.PawHold,Gait.Idle,Change.SkipJump);
            if(p.Paw)return Performance(p);
            return new(Node.Idle,Gait.Idle,Change.Finish);
        }
        if(p.Paw)
        {
            Node target=p.PawLoop?Node.Story:skipJump?Node.PawHold:Node.PawIntro;
            if(key.Node!=target || !externalPaw && target is Node.PawIntro or Node.Story)return Performance(p);
            return default;
        }
        if(key.Group==Branch.Performance)
        {
            if(opt.BuiltInIdle && (!opt.AutoPaw || f.Input!=StrideKey.None || m.Moving))
                return new(Node.Idle,Gait.Idle,Change.Settle);
            if(key.Node==Node.PawHold && skipJump)return default;
            if(externalPaw || !opt.AutoPaw)return new(Node.Idle,Gait.Idle,Change.Settle);
            if(key.Node==Node.PawIntro && age>=bank.Theatre.Intro.Duration)
                return new(opt.BuiltInIdle?Node.Story:Node.PawHold,Gait.Idle,Change.Finish);
            return default;
        }
        if(key.Node==Node.TurnStand)
            return clock>=length?new(Node.Idle,Gait.Idle,Change.Finish):default;
        if(turns && m.StandArc!=0 && !held)return new(Node.TurnStand,Gait.Idle,Change.Face,PivotMode.Stationary,m.StandArc);
        if(opt.Transitions && preview!=Gait.Idle && !held && !m.Moving)
            return new(Node.Brake,preview,Change.Demo,Side:previewSide);
        if(opt.AutoPaw && !held && (!opt.BuiltInIdle || f.Input==StrideKey.None) && stationary>=opt.IdleDelay)
            return new(Node.PawIntro,Gait.Idle,Change.Intro);
        return default;
    }
    private Demand Performance(Playback p)=>p.PawLoop?new(Node.Story,Gait.Idle,Change.Synchronize):
        skipJump?new(Node.PawHold,Gait.Idle,Change.SkipJump):new(Node.PawIntro,Gait.Idle,Change.Synchronize);

    private void Enter(Demand next,in FrameInput f,in Settings opt,in Trajectory m,PlantHint support)
    {
        var before=key;
        bool wasCut=(before.Node is Node.Brake or Node.Dash or Node.Pivot or Node.Start or Node.TurnStart)
            && clock<length-.026f;
        if(wasCut)Interrupts++;
        fromHop=matchJog && next.Node==Node.Stride && next.Cause==Change.Finish;
        oppositeLanding=null;
        approachRate=Math.Clamp(stride.Cadence,1.5f,1.95f);
        matchJog=next.Node==Node.Pivot && next.Gait==Gait.Run && !m.Cross && !f.LateralInput &&
            (opt.Profile??MotionProfile.Authored)==MotionProfile.Authored;
        rising=next.Cause==Change.Shift && next.Node==Node.Stride && next.Gait==Gait.Run &&
            before.Gait==Gait.Walk && opt.Transitions &&
            (opt.Profile??MotionProfile.Authored)==MotionProfile.Authored &&
            !lateralLast && !f.LateralInput && f.Binding.Strafe==0 && !f.Binding.NativeLead;
        if(rising)
        {
            walkRate=stride.Cadence;
            walkPhase=Frac(stride.Phase+walkRate*f.Dt);
        }
        float boost=Math.Clamp(stride.Cadence*Gait.Run.Period(),1,1.24f);
        // Keep the loop at its native playback scale (including 1.24x).
        // Carry just part of the boost through the deceleration take.
        float tempo=1+.45f*(boost-1);
        slow=next.Node==Node.Downshift && next.Gait==Gait.Walk && before.Gait==Gait.Run &&
            (opt.Profile??MotionProfile.Authored)==MotionProfile.Authored &&
            !lateralLast && !f.LateralInput && f.Binding.Strafe==0
            ?Search.Slow(support,stride.Phase,f.Dt*tempo,before.Turning,FootfallClock.Target(f.Binding),
                boost/tempo/(f.Binding.Length is >.7f and <1.35f?f.Binding.Length:Gait.Walk.Period()),tempo):default;
        var side=slow.Active?slow.Side:next.Side??tree.SelectSide(next,before,stride.Phase,m,support);
        jumpExit=default;
        bool rossi=bank.Kit.Rossi && (opt.Profile??MotionProfile.Authored)==MotionProfile.Authored;
        // A standing sprint can be preceded by a few native run samples.
        // A first step that is still being blended in isn't a rolling dash.
        bool rollingDash=next.Node==Node.Dash && before.Moving &&
            !(before.Node==Node.Start && age<.18f);
        // When already moving, the planted foot takes priority over the
        // phase of the (usually just reset) destination sprint timeline.
        if(rossi && !rollingDash && next.Node is Node.Start or Node.Dash && next.Side==null)
            side=RossiBlend.SideFor(next.Gait,bank,f.Binding,side);
        if(rossi && rollingDash && next.Side==null && support.Pose.Usable)
            side=Search.DashSide(support,side);
        if(rossi && next.Node==Node.Stride && next.Cause==Change.Recover &&
           before is {Node:Node.Land,Gait:not Gait.Idle} && before.Gait==next.Gait &&
           !f.LateralInput && f.Binding.Strafe==0 && !m.Reverse)
            jumpExit=jump.Exit(f.Dt);
        lead=brakingFrom=0;brakeLead=null;
        if(next.Mode==PivotMode.Keys && next.Gait==Gait.Sprint)
        {
            bool carry=before is { Node:Node.Brake,Gait:Gait.Sprint } && !demo && clock<.215f;
            brakeLead=carry?action:bank.Pair(Gait.Sprint,Gait.Idle,side);
            brakingFrom=carry?clock:0;
        }
        turnKey=next.Mode==PivotMode.Keys?f.Input:StrideKey.None;
        sidePivot=m.Cross?turnKey:StrideKey.None;
        if(sidePivot.SideKey())sources.Clear();
        key=new(next.Node,next.Gait,next.Mode,side,++sequence);
        shortStop=key.Node==Node.Idle && (before.Moving || before.Turning || before.Group==Branch.Jump);
        Transitions++;reason=next.Cause;
        age=clock=0;earlyJoin=-1;sourceRate=1;metered=fullTurn=false;
        action=null;pivot=null;depth=1;curve=0;entryGain=1;
        demo=next.Cause==Change.Demo;
        externalPaw=f.Binding.Paw;
        if(key.Moving || key.Node==Node.Idle){skipJump=false;}
        if(!key.Moving)
        {
            if(sideApproach)sources.Clear();
            sideApproach=false;
            movingFor=0;
        }
        join=next.Cause switch
        {
            Change.Acquire=>.135f, Change.Resume=>.155f, Change.Shift=>.158f,
            Change.Synchronize=>.132f, Change.Finish=>.075f,
            // Camera and key reversals enter the same pivot once.
            Change.Reverse or Change.Sweep=>next.Gait==Gait.Sprint?.156f:.144f,
            Change.Release=>next.Gait==Gait.Sprint?.154f:.142f,
            Change.LateralStop=>opt.Profile?.StockOnly==true?.145f:before.Gait==Gait.Walk?.268f:.348f, Change.Demo=>.22f, _=>.121f
        };
        if(wasCut)join=Math.Max(join,.142f);
        if(rossi && key.Node is Node.Start or Node.Dash)
            join=Math.Max(join,rollingDash?.24f:.20f);
        if(key.Group==Branch.Jump)
        {
            // Drop every ground latch here, including an interrupted
            // motion-warp, A/D sample and retained dash. One pose graph.
            stride.Clear();warp.Clear();facing=default;tree.Clear();sources.Clear();cursor.Clear();
            length=float.PositiveInfinity;return;
        }
        if(next.Cause==Change.Recover)join=key.Node==Node.Idle?.205f:.164f;
        switch(key.Node)
        {
            case Node.Pivot:
            case Node.TurnStart:
            case Node.TurnStand:
                var type=TurnBank.Kind(key);
                pivot=bank.Turns.Get(type,side);action=pivot.Clip;
                sourceRate=type switch {ActionKey.WalkPivot or ActionKey.WalkStart=>1.68f,ActionKey.SprintStart=>1.16f,
                    ActionKey.IdlePivot=>2.18f,_=>1};
                if(key.Mode==PivotMode.Curve){curve=next.Arc;depth=CourseGesture.Depth(curve);}
                Pivots++;
                break;
            case Node.Dash:
                action=rossi && !rollingDash?bank.Pair(Gait.Idle,Gait.Sprint,side):
                    bank.Turns.Get(ActionKey.Dash,side).Clip;
                Sprints++;join=Math.Max(join,.146f);
                break;
            case Node.Start:
                action=!rossi && f.Binding.NativeLead && key.Gait==Gait.Run?bank.Lead:bank.Pair(Gait.Idle,key.Gait,side);
                break;
            case Node.Downshift:
                action=bank.Pair(before.Gait,key.Gait,side);
                break;
            case Node.Brake:
                action=bank.Pair(key.Gait,Gait.Idle,side);
                skipJump=key.Gait==Gait.Sprint && !demo && bank.Kit.Rest==RestStyle.Paw;
                earlyJoin=f.Binding.Paw?0:-1;
                entryGain=demo?1:Math.Clamp(observedSpeed/key.Gait.Nominal(),.38f,1);
                Stops++;
                break;
            case Node.PawIntro:
                action=externalPaw && f.Binding.Length<2.3f?bank.Theatre.Short:bank.Theatre.Intro;
                break;
            case Node.PawHold:action=bank.Paw;break;
            case Node.Story:action=bank.Theatre.Story;break;
        }
        if(opt.Profile is {} profile)
        {
            if(pivot!=null){pivot=profile.Resolve(pivot);action=pivot.Clip;}
            else if(action!=null)action=profile.Resolve(action);
        }
        length=action?.Duration??float.PositiveInfinity;
        if(key.Node==Node.Pivot && key.Gait==Gait.Run)
        {
            length=JogTurn.End;
            join=JogTurn.Join;
        }
        bool carryBeat=next.Cause==Change.Finish && key.Node==Node.Stride &&
            before.Moving && before.Gait==key.Gait;
        stride.Enter(key,before,action,f,sourceRate,carryBeat,
            (opt.Profile??MotionProfile.Authored)==MotionProfile.Authored && !sidePivot.SideKey(),
            rossi && (key.Node is Node.Start or Node.Dash || next.Cause==Change.Recover ||
                next.Cause==Change.Finish && before.Node is Node.Start or Node.Dash));
        warp.Enter(key,before,m,f,next.Arc,entryGain,adaptive);
    }
}
