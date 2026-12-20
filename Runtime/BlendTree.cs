using System.Numerics;
using static Kinesis.MotionMath;

namespace Kinesis;

// A stride has two alternating contacts. Offsets are the centres of the
// left contact windows on the equipped Peet mesh (walk, run, sprint).
internal sealed class StrideClock
{
    private bool first;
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
    internal static float Centre(Gait gait)=>gait switch
    { Gait.Walk=>1.5f/64, Gait.Run=>.5f/40, Gait.Sprint=>-1f/42, _=>0 };
    internal void Clear(){sound.Reset();trim=0;prepared=false;cycle=Rate=Phase=0;first=true;}
    internal void Enter(StateKey key,StateKey before,Clip? clip,in FrameInput f,float rate,bool carryBeat=false)
    {
        var g=key.Moving?key.Gait:Gait.Idle;
        trim=0;prepared=false;
        if(!carryBeat)sound.Reset();
        if(key.Node==Node.Stride && before.Moving)return;
        first=true;
        if(!key.Moving)
        {cycle=0;Rate=.5f;return;}
        float p=before.Moving?cycle+Centre(g):f.Binding.Phase;
        Rate=1/g.Period();
        if(key.Node==Node.Pivot)
        {
            // Measured take-off and normalized destination foot markers.
            bool l=key.Side==Side.Left;
            var (at,marker)=g==Gait.Walk?(l?(.38642f,.04417f):(.39305f,.54718f)):
                (l?(.46643f,.10371f):(.49426f,.68681f));
            p=g==Gait.Run?JogTurn.Entry(l):marker-clip!.Duration*at/g.Period();
            Rate=rate/g.Period();
        }
        else if(clip!=null && key.Node is Node.Start or Node.Dash or Node.TurnStart)
            p=clip.Out-clip.Duration/rate/g.Period();
        cycle=Frac(p-Centre(g));
    }
    internal void Align(Gait gait,float phase)
    {
        cycle=Frac(phase-Centre(gait));first=true;
    }
    internal void Delay(float seconds,Gait gait)=>cycle=Frac(cycle-seconds/gait.Period());
    internal float Tick(Gait g,in FrameInput f,in Trajectory m,StateKey key,float dt,bool sync,float age)
    {
        float speed=g==Gait.Idle?1:Math.Clamp(m.Smoothed/g.Nominal(),.74f,1.11f);
        float normal=1/g.Period();
        // Only the local stride clock is retimed. The phase inside a
        // transition clip never comes from a changing native blend weight.
        // Seed the underlying loop while the start clip still covers it.
        // Its own action clock stays independent throughout the fade.
        bool jog=key.Node==Node.Pivot && key.Gait==Gait.Run;
        if(sync && (jog || key.Node is Node.Stride or Node.Start) && f.Binding.Gait==g && g!=Gait.Idle &&
           !f.Binding.NativeLead && !f.Binding.Paw && f.Binding.Strafe==0 &&
           f.Input!=StrideKey.Lateral && m.Moving && !first)
        {
            float outlet=FootfallClock.Target(f.Binding);
            // While the run turn completely masks the destination clip,
            // acquire the actual event phase and any speed buff in the
            // background. Never seek the visible rotation or landing.
            if(jog && age<=JogTurn.Loaded)cycle=Frac(outlet-Centre(g)-Rate*dt);
            Rate=sound.Advance(Frac(cycle+Centre(g)),outlet,normal,dt);
        }
        else if(key.Node!=Node.Pivot)
        {
            sound.Reset();
            float target=key.Node==Node.Stride?normal*(.55f+.45f*speed):normal;
            Rate+=(target-Rate)*Damp(dt,.099f);
        }
        if(!first)cycle=Frac(cycle+Rate*dt);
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
    private float lateral,grade,ratio,previousHeading,wake;
    private bool hasCourse;
    private Gait dominant;
    internal void Clear(){hasCourse=false;wake=lateral=grade=ratio=0;dominant=Gait.Idle;}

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

    private StridePose Base(Gait g,float phase,float rate,in Trajectory m,in FrameInput f,StateKey key,MotionProfile pack,in FacingBlend steering)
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
            speed/=Math.Clamp(rate*g.Period(),1,1.65f);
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
        if(key.Turning)wake=lateral=0;
        lateral+=(turn-lateral)*Damp(dt,.10f);
        wake+=(lateral-wake)*Damp(dt,.125f);
        grade+=(m.Slope-grade)*Damp(dt,.12f);
        float arc=Math.Max(0,Math.Abs(lateral)-.025f)*.74f;
        float slope=Math.Abs(grade)*.45f*(1-arc);
        var directions=bank.Directions;
        var curves=new DirectionPose(arc>.001f?directions.Bend(g,lateral):null,
            slope>.001f?directions.Grade(g,grade):null,arc,slope,directions.Hair(wake,grade),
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
        float stretch=moving?Math.Clamp(m.Smoothed/(speedOfCycle*Math.Clamp(rate*g.Period(),.75f,1.3f)),.85f,1.12f):1;
        return new(Cycle(g),share>.0001f?Cycle(other):default,share,curves,phase,rate,stretch);
    }

    internal static float LaunchLag(float age)=>.074f*Ease(age/.128f)*(1-Ease((age-.21f)/.41f));

    internal PoseTree Evaluate(StateKey key,Clip? clip,float clock,float age,float sourceRate,
        float phase,float phaseRate,in Trajectory m,in FrameInput f,in Settings opt,float join,
        float earlyJoin,float depth,float entryGain,bool external,in FacingBlend steering)
    {
        var g=key.Moving?key.Gait:Gait.Idle;
        var basis=Base(g,phase,phaseRate,m,f,key,opt.Profile??MotionProfile.Authored,steering);
        if(clip==null)return new(basis,default,default,join);
        float t=clock,d=clip.Duration;
        float left=Math.Max(0,d-t);
        var mask=Layers.Full;
        bool loop=false;
        switch(key.Node)
        {
            case Node.PawIntro:
            case Node.Story:
                if(external)t=f.Binding.ClipSeconds;
                break;
            case Node.PawHold:loop=true;break;
            case Node.Pivot:
                bool l=key.Side==Side.Left;
                float at=g==Gait.Walk?(l?.38642f:.39305f):(l?.46643f:.49426f);
                float amount=g==Gait.Run?JogTurn.Influence(t):Ease(left/(d*(1-at)));
                mask=new(amount*depth,amount*(.32f+.68f*depth),amount*depth);
                break;
            case Node.TurnStand:
            case Node.TurnStart:
                float face=Ease(left/(sourceRate*.265f));
                mask=new(face,face,face);
                break;
            case Node.Dash:
                // Hold the low launch pose into the first loaded step.
                float lag=LaunchLag(age);
                t=Math.Max(0,clock-lag);
                mask=new(Ease(left/.30f),Ease(left/.37f),Ease(left/.28f));
                break;
            case Node.Start:
                mask=new(Ease(left/.32f),Ease(left/.385f),Ease(left/.28f));
                break;
            case Node.Downshift:
                float slow=.82f*Ease(left/.37f);
                mask=new(slow,.30f*slow,slow);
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
        return new(basis,new(clip,loop?t:Math.Min(t,d),sourceRate,loop),mask,join);
    }
}
