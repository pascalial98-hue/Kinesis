using System.Numerics;
using static Kinesis.MotionMath;

namespace Kinesis;

// The transition may try to plant the same foot again just before the
// native walk reclaims it. Distribute that lead over the swing, keeping
// both the first contact and the graph's original release deadline.
// The linear section has 130 ms velocity ramps. At the largest delay
// the sample still advances at 63% of the take rate, never backwards.
internal readonly record struct StepTiming(float Delay,float Start,float Recovery=0)
{
    internal float Sample(float seconds)
    {
        if(Recovery>0)
        {
            // A rolling launch can start on a compressed pose. Load it
            // progressively, then pay back the delay before the loop.
            float v=1-Unit(seconds/Start);
            return seconds-Delay*(1-v*v)*(1-Ease((seconds-Start)/Recovery));
        }
        if(Delay<=0 || seconds<=Start)return seconds;
        const float width=.88f,ramp=.13f;
        float x=seconds-Start;
        if(x>=width)return seconds-Delay;
        float progress=x-.5f*ramp;
        if(x<ramp)progress=.5f*x*x/ramp;
        else if(x>width-ramp)progress=width-ramp-.5f*(width-x)*(width-x)/ramp;
        return seconds-Delay/(width-ramp)*progress;
    }
}

// The two run->walk takes begin one half-stride apart. Their first
// twenty samples still describe running. Match this overlapping section
// to the outgoing fitted legs instead of resetting to the walk binding.
internal readonly record struct GaitTransfer(Clip? Take,Side Side,float Entry,float Tempo,StepTiming Timing=default)
{
    internal bool Active=>Take!=null;

    internal static Layers Mask(float left)=>new(Ease(left/.40f),Ease(left/.46f),Ease(left/.40f));

    // The running and walking pads have different forward arcs. Express
    // the loaded step in cycle units, with the exact velocity of each
    // cycle at the two ends. The last part is already the walking loop.
    internal float Phase(float t)
    {
        var c=Take!;
        const float span=40/60f;
        float run=1/Gait.Run.Period(),walk=1/Gait.Walk.Period();
        float end=c.Out+(t-c.Duration)*walk;
        if(t>=span)return Frac(end);
        float diff=PhaseError(c.In,c.Out-c.Duration*walk);
        float u=t/span, left=1-u;
        return Frac(end+diff*(1-Ease(u))+(run-walk)*t*left*left);
    }
}

internal sealed partial class PhaseSearch
{
    private readonly record struct Step(Side Side,Clip Take,float Time,LegDescriptor Pose,
        Vector3 Left,Vector3 Right,Balance Body);
    // Both takes are sampled at 60 Hz. Frames 14..28 cover the
    // exchange of the running support, before the walk settles.
    private const int First=14,Last=28,Window=Last-First+1;
    private readonly Step[] easing=new Step[2*Window];
    private readonly Vector2[][] floors=new Vector2[2][];

    private void PrepareSteps()
    {
        for(int side=0;side<2;side++)
        {
            var c=bank.Pair(Gait.Run,Gait.Walk,(Side)side);
            floors[side]=new Vector2[c.Frames];
            var previous=Read(c,0);
            var frame=previous;
            for(int i=0;i<c.Frames;i++)
            {
                var next=Read(c,(i+1)/60f);
                floors[side][i]=new(frame.Legs.LeftHeight,frame.Legs.RightHeight);
                var a=previous.Legs;
                var b=next.Legs;
                if(i is >=First and <=Last)
                    easing[side*Window+i-First]=new((Side)side,c,i/60f,frame.Legs,
                        Limit((b.Left-a.Left)*30,8),Limit((b.Right-a.Right)*30,8),frame.Body);
                previous=frame;frame=next;
            }
        }
    }

    internal GaitTransfer Slow(in PlantHint foot,float phase,float dt,bool turning,float outlet,float frequency,float tempo)
    {
        // Penalize an airborne pad at the two upcoming native cues.
        // All times below are measured in seconds of the transition take.
        float Contact(in GaitTransfer trial,float when,bool left)
        {
            int i=(int)MathF.Round((trial.Entry+when)*60);
            var data=floors[(int)trial.Side];
            if((uint)i>=(uint)data.Length)return 0;
            float active=Ease((trial.Take!.Duration-trial.Entry-when)/.4f)*Ease(when/.15f);
            float h=left?data[i].X:data[i].Y;
            return active*Ease((h-.012f)/.035f);
        }
        float right=Frac(19/64f-outlet),left=Frac(right+.5f);
        float cycle=Frac(phase-StrideClock.Centre(Gait.Run)+.375f);
        var load=cycle<.50f?Side.Left:Side.Right;
        float best=float.PositiveInfinity;
        GaitTransfer transfer=default;
        foreach(ref readonly var step in easing.AsSpan())
        {
            var trial=new GaitTransfer(step.Take,step.Side,step.Time+dt,tempo);
            float until=(step.Side==Side.Left?left:right)/frequency;
            float catchAt=float.Lerp(.30f,.415f+.34f*(tempo-1),Ease((until-.33f)/.28f));
            if(trial.Entry>Math.Max(catchAt,.24f+dt))continue;
            float distance=PhaseError(phase,trial.Phase(step.Time));
            float horizon=Math.Max(.15f,step.Take.Duration-trial.Entry-.215f);
            float arrival=PhaseError(step.Take.Out-.215f/Gait.Walk.Period(),outlet+horizon*frequency);
            float score=distance*distance*(turning?.65f:10)+arrival*arrival*36;
            if(step.Side!=load)score+=turning?3:35;
            score+=35*(Contact(trial,left/frequency,true)+Contact(trial,right/frequency,false));
            score+=7*(Contact(trial,(left+.065f)/frequency,true)+Contact(trial,(right+.065f)/frequency,false));
            if(foot.Pose.Usable)
            {
                score+=step.Pose.Cost(foot.Pose);
                score+=.012f*(Vector3.DistanceSquared(step.Left,foot.VelocityL)+
                    Vector3.DistanceSquared(step.Right,foot.VelocityR));
                if(foot.Body.Pose.Ready)score+=.25f*step.Body.Cost(foot.Body);
            }
            if(score>=best)continue;
            best=score;
            transfer=trial;
        }
        // Only an incoming walk near loop zero has its first right
        // cue about .30 cycles away (.3125 on the authored clock).
        // A continuing walk and an interrupted turn keep their own timing.
        if(transfer.Active && !turning && right is >=.245f and <=.3125f)
        {
            float span=transfer.Take!.Duration-transfer.Entry;
            float early=PhaseError(transfer.Take.Out,outlet+span*frequency);
            if(early>.01f)
            {
                // Recover some extra lead for the pad making contact
                // before the end marker. If the runner was already on
                // that foot, let the other leg leave sooner.
                float cue=16/40f+(transfer.Side==Side.Left?.5f:0);
                float loaded=Ease((PhaseError(phase,cue)-.025f)/.20f);
                float delay=Math.Min(.275f,(early+.045f)/frequency);
                transfer=transfer with {Timing=new(delay,.41f+.155f*loaded)};
            }
        }
        return transfer;
    }
}
