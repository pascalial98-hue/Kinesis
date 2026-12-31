using System.Numerics;
using static Kinesis.MotionMath;

namespace Kinesis;

// The sole path from a state decision to a Peet skeleton. No branch owns
// an auxiliary player or writes a pose after another branch has won.
internal sealed class PosePipeline(MotionBank bank)
{
    private readonly PoseTransition transition=new(bank);
    private readonly AerialLayer? ride=bank.Kit.HasAerial?new(bank):null;
    private Quaternion lastParent;
    private readonly ContactFit contact=new(bank);
    private readonly SpineLead spine=new(bank);
    private readonly SecondaryMotion secondary=new(bank);
    internal readonly WeightResponse Weight=new(bank);
    private readonly BonePose[] ahead=new BonePose[bank.Joints.Length];
    private readonly BonePose[] forwardStep=new BonePose[bank.Joints.Length];
    private readonly BonePose[] sideStep=new BonePose[bank.Joints.Length];
    internal readonly BonePose[] Output=new BonePose[bank.Joints.Length];
    internal readonly bool[] Dirty=new bool[bank.Joints.Length];
    internal PlantHint Support{get;private set;}=PlantHint.Air;
    internal bool Blending=>transition.Active;
    internal float Grip=>contact.Grip;
    internal void Reset(){ride?.Reset();lastParent=default;Support=PlantHint.Air;transition.Clear();contact.Clear();secondary.Clear();Weight.Clear();}

    private void SampleTree(in PoseTree tree,ReadOnlySpan<BonePose> live,float advance,BonePose[] into,float ratio)
    {
        var baseLayer=tree.Basis;var dir=baseLayer.Direction;
        var lower=baseLayer.Low.SampleAt(advance);
        bool mix=baseLayer.High.Clip!=null;
        var higher=mix?baseLayer.High.SampleAt(advance):default;
        float phase=Frac(baseLayer.Phase+baseLayer.Rate*advance);
        var curve=dir.Curve?.Phase(phase,Foot.Peet)??default;
        var hill=dir.Grade?.Phase(phase,Foot.Peet)??default;
        bool overlay=tree.Action.Clip!=null;
        var action=advance==0 && tree.Root.Valid?tree.Root.Bones:overlay?tree.SampleAction(advance):default;
        float skipMix=tree.Skip.Weight(advance);
        var skipping=skipMix>0?tree.Skip.Take.SampleAt(advance):default;
        var exit=tree.WalkOff;
        var walking=exit.Active?exit.Source.SampleAt(advance):default;
        bool swap=tree.LandingMix>0 && tree.Landing.Clip!=null;
        var receiver=swap?tree.Landing.SampleAt(advance):default;
        bool loading=tree.BrakeWeight>0 && tree.BrakeLead.Clip!=null;
        var brake=loading?tree.BrakeLead.SampleAt(advance):default;
        var sources=tree.Sources;
        var reference=sources.BaseReference?.Phase(phase,Foot.Peet)??default;
        // Live gait slots keep the game's stride, timing and arm animation.
        // At the live phase, the midpoint of the two authored arcs cancels
        // their common stride. Half the relative rotation gives the bank.
        bool dynamicBank=sources.Live>0 && dir.Opposite!=null && dir.Curve!=null;
        float phaseLive=Frac(dir.LivePhase+baseLayer.Rate*advance);
        var inner=dynamicBank?dir.Curve!.Phase(phaseLive,Foot.Peet):default;
        var outer=dynamicBank?dir.Opposite!.Phase(phaseLive,Foot.Peet):default;
        var side=sources.Side.Clip!=null?sources.Side.SampleAt(advance):default;
        for(int j=0;j<into.Length;j++)
        {
            var joint=bank.Joints[j];
            if(joint.NativePhysics){into[j]=live[j];continue;}
            bool move=joint.Index==1;
            var src=live[j].Offset;
            BonePose Read(in Sample s)=>new(s.Rotation(j),move?s.Local(joint.Index):src);
            var p=Read(lower);
            if(mix)p=BonePose.Mix(p,Read(higher),baseLayer.Ratio);
            // For an external gait transfer only the bend / grade delta
            // relative to its reference cycle. Preserve the new base pose.
            BonePose Direction(in Sample sample)
            {
                var target=Read(sample);
                if(reference.Clip==null)return target;
                var neutral=Read(reference);
                var custom=Read(lower);
                return new(Quaternion.Normalize(target.Rotation*Quaternion.Conjugate(neutral.Rotation)*custom.Rotation),
                    custom.Offset+(target.Offset-neutral.Offset));
            }
            if(dir.Curve!=null)p=BonePose.Mix(p,Direction(curve),dir.Bend);
            if(dir.Grade!=null)p=BonePose.Mix(p,Direction(hill),dir.Slope);
            if(overlay)
            {
                var turn=Read(action);
                if(swap)turn=BonePose.Mix(turn,Read(receiver),tree.LandingMix);
                p=BonePose.Mix(p,turn,tree.Mask.For(joint.Part));
            }
            if(skipMix>0)p=BonePose.Mix(p,Read(skipping),skipMix);
            if(exit.Active)p=BonePose.Mix(p,Read(walking),exit.Weight);
            if(loading)p=BonePose.Mix(p,Read(brake),tree.BrakeWeight);
            if(sources.Live>0)
            {
                p=live[j];
                if(dynamicBank && (joint.Part==Part.Leg || joint.Index is 4 or 11 or 22 or 33 or 46))
                {
                    float gain=.5f*dir.Bend;
                    if(joint.Index==1)
                        p.Offset.X+=gain*(inner.Local(1).X-outer.Local(1).X);
                    else
                    {
                        var arc=inner.Rotation(j)*Quaternion.Conjugate(outer.Rotation(j));
                        p.Rotation=Quaternion.Slerp(Quaternion.Identity,arc,gain)*p.Rotation;
                    }
                }
            }
            if(sources.Lateral>0 && (sources.Live<=0 || sources.Side.Clip!=null))
            {
                var replacement=sources.Side.Clip==null?live[j]:Read(side);
                if(sources.Entry.Moving && advance==0 && joint.Part==Part.Leg)
                { forwardStep[j]=p;sideStep[j]=replacement; }
                p=BonePose.Mix(p,replacement,sources.Weight(joint));
            }
            p.Rotation=Quaternion.Normalize(p.Rotation);
            into[j]=p;
        }
        if(bank.Knife is {} knife && action.Clip==bank.Theatre.Story)
            knife.Fit(into,action.A+action.Weight,ratio,tree.Mask.Core);
    }

    // Stage only graph-owned channels. A skipped write preserves the game's own
    // local pose, scale, translation and any later physics update on this tick.
    // Terrain can still add a small lift to a live skirt root after this pass.
    internal void StageBody(PoseEdits stage,ReadOnlySpan<int> indices,float ratio)
    {
        stage.Begin();
        for(int j=0;j<indices.Length;j++)
        {
            if(indices[j]<=0 || !Dirty[j] || bank.Joints[j].NativePhysics)continue;
            var output=j==0?Midlander.ToBody(Output[j],ratio):Output[j];
            stage.Put(indices[j],output,bank.Joints[j].Index==1);
        }
    }

    internal bool Evaluate(ReadOnlySpan<BonePose> live,in AnimationFrame frame,in Gains gains,
        Quaternion parent,Vector2 measuredXZ,float scale,bool inPlace=false,float ratio=1)
    {
        if(!frame.Active || !frame.Input.Valid || live.Length!=Output.Length ||
           !(parent.LengthSquared() is >.92f and <1.08f) || !(scale is >.4f and <2.5f) ||
           !(Vector2.DistanceSquared(measuredXZ,frame.Input.Position)<.91f))
        { Reset();return false; }
        float dt=frame.Input.Dt;
        bool cut=transition.NeedsCut(frame);
        bool fromStaff=cut && ride is {Visible:true} && frame.State.Group==Branch.Jump;
        if(fromStaff)
        {
            // The hidden ground graph can be in the middle of a pivot.
            // A real jump must depart from the visible seat, not that graph.
            ride!.Reset();
            Weight.Clear();
        }
        else
        {
            ride?.Restore(Output);
            if(cut && frame.State.Group is Branch.Performance or Branch.Jump)transition.ReleaseContact(Weight.ContactSource(Output));
        }
        if(cut && frame.State.Group==Branch.Jump && lastParent.LengthSquared()>.9f)
        {
            var change=Quaternion.Normalize(Quaternion.Conjugate(parent)*lastParent);
            transition.CarryBody(Weight.ContactSource(Output),change,fromStaff);
        }
        lastParent=parent;
        SampleTree(frame.Tree,live,0,Output,ratio);
        bool splice=frame.Tree.Sources.Entry.Splice && (!cut || frame.Cause==Change.Resume);
        if(cut || splice)
        {
            SampleTree(frame.Tree,live,PoseTransition.Ahead,ahead,ratio);
            if(cut)contact.Handoff(frame,Support,Output);
            transition.Begin(frame,live,Output,ahead,Support.Pose,splice,fromStaff);
        }
        transition.Resolve(Output,dt,cut || splice);
        var warp=frame.Warp;
        var basis=Quaternion.Normalize(parent);
        // The solver lives in the visual body's axes. Native root rotation
        // belongs exclusively to the conversion at the submission boundary.
        // Integrating IK in the live parent's local frame makes an old foot
        // correction swing around the actor when FF turns that parent.
        // The clone can have arbitrary pitch/roll. Only append a local
        // remainder; never replace the photographer's parent transform.
        var visual=inPlace?Quaternion.Normalize(basis*Yaw(Wrap(warp.Heading-frame.Input.RigYaw)*warp.Authority)):
            warp.Authority>=1?Yaw(warp.Heading):
            warp.Authority>0?Quaternion.Normalize(Quaternion.Slerp(basis,Yaw(warp.Heading),warp.Authority)):basis;
        ref var waist=ref Output[0];
        waist.Offset+=Vector3.Transform(XZ(warp.WeightShift/scale),Quaternion.Conjugate(visual));
        spine.Apply(Output,warp.Look,warp.Lean);
        // A stride preview has no physical trajectory to fit the feet to.
        // A frozen foot constraint here would pull the clone off its mark.
        if(inPlace && (frame.State.Group==Branch.Travelling || frame.State.Turning))contact.Clear();
        else if(frame.State.InAir)
        {
            contact.Clear();
            // During the native windup only, keep the departing pad
            // outside the floor. There is no air lock or pelvis IK.
            if(frame.State.Node==Node.Takeoff && frame.Age<.204f)
                waist.Offset.Y+=Math.Max(0,.001f-contact.Support(Output,Foot.Peet).Height)*
                    (1-Ease((frame.Age-.108f)/.096f));
        }
        else
        {
            var lift=frame.Tree.Sources.Entry.Moving
                ?contact.SwingClearance(forwardStep,sideStep,frame.Tree.Sources):default;
            contact.Project(Output,frame,visual,measuredXZ,scale,cut,lift);
        }
        transition.KeepLanding(Output);
        var features=contact.Features(Output,frame.Adaptive);
        var old=Support.Pose;
        Support=contact.Support(Output,Foot.Peet) with
        {
            Pose=features,
            Body=frame.Adaptive?Balance.Capture(bank.Posture.Read(Output),Support.Body.Pose,
                old.Usable?(features.Pelvis-old.Pelvis)/dt:default,1/dt):default,
            VelocityL=old.Usable?Limit((features.Left-old.Left)/dt,8):default,
            VelocityR=old.Usable?Limit((features.Right-old.Right)/dt,8):default
        };
        if(warp.Authority>0)
        {
            var toLocal=Quaternion.Normalize(Quaternion.Conjugate(basis)*visual);
            waist.Rotation=Quaternion.Normalize(toLocal*waist.Rotation);
            waist.Offset=Vector3.Transform(waist.Offset,toLocal);
        }
        secondary.Apply(live,Output,Dirty,gains,frame);
        Weight.Apply(Output,Dirty,contact,features,frame,gains,basis,visual);
        if(inPlace && frame.Aerial.Active)
        {
            // Preserve free GPose root rotation, including pitch and roll.
            var localRide=frame.Aerial with {Heading=Wrap(frame.Aerial.Heading-frame.Input.RigYaw)};
            var localBody=Quaternion.Normalize(Quaternion.Conjugate(basis)*visual);
            ride?.Apply(localRide,Output,Dirty,Quaternion.Identity,localBody,contact);
        }
        else ride?.Apply(frame.Aerial,Output,Dirty,basis,visual,contact);
        for(int j=0;j<Output.Length;j++)
        {
            if(!Dirty[j])continue;
            ref readonly var p=ref Output[j];
            if(!(p.Rotation.LengthSquared() is >.999f and <1.001f) ||
               (bank.Joints[j].Index==1 && !(p.Offset.LengthSquared()<4)))
            {Reset();return false;}
        }
        return true;
    }
}

// Apply a small transient look lead through the existing local hierarchy.
// Rotate around world up expressed in each parent's space. This avoids
// introducing a roll when the sprint pose is folded over the planted foot.
internal sealed class SpineLead
{
    private readonly int[] chain;
    internal SpineLead(MotionBank bank)
    {
        string[] names=["n_hara","j_sebo_a","j_sebo_b","j_sebo_c","j_kubi","j_kao"];
        chain=Array.ConvertAll(names,n=>Array.FindIndex(bank.Joints,x=>x.Name==n));
        for(int i=0;i<chain.Length;i++)
            if(chain[i]<0 || i>0 && bank.Joints[chain[i]].Parent!=names[i-1])
                throw new InvalidDataException("Peet spine binding "+names[i]);
    }
    internal void Apply(BonePose[] pose,float radians,float lean)
    {
        if(Math.Abs(radians)+Math.Abs(lean)<.00002f || !float.IsFinite(radians+lean))return;
        ReadOnlySpan<float> share=[.12f,.16f,.22f,.28f,.22f];
        Quaternion parent=pose[chain[0]].Rotation;
        for(int j=1;j<chain.Length;j++)
        {
            ref var bone=ref pose[chain[j]];
            Vector3 up=Vector3.Transform(Vector3.UnitY,Quaternion.Conjugate(parent));
            var local=Quaternion.CreateFromAxisAngle(up,share[j-1]*radians);
            if(Math.Abs(lean)>.00002f)
            {
                var forward=Vector3.Transform(Vector3.UnitZ,Quaternion.Conjugate(parent));
                float weight=j switch{1=>.32f,2=>.37f,3=>.31f,4=>-.24f,_=>-.31f};
                local=Quaternion.CreateFromAxisAngle(forward,-weight*lean)*local;
            }
            bone.Rotation=Quaternion.Normalize(local*bone.Rotation);
            parent=Quaternion.Normalize(parent*bone.Rotation);
        }
    }
}
