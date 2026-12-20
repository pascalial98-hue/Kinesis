using System.Numerics;
using static Kinesis.MotionMath;

namespace Kinesis;

// The source's clavicle reference slopes down on c0801 even at rest.
// Rebase the embedded set once in upper-chest space. A replacement SPM,
// live game samples and the hand-authored prop performance do not have
// this bind mismatch. No bone positions or actor-specific scales are used.
internal sealed class ShoulderFit
{
    private readonly int[] collars, arms;
    internal ShoulderFit(Joint[] joints)
    {
        int Find(int index,string name,string parent)
        {
            int j=Array.FindIndex(joints,x=>x.Index==index && x.Name==name && x.Parent==parent);
            return j>=0?j:throw new InvalidDataException("Shoulder chain "+name);
        }
        collars=[Find(34,"j_sako_l","j_sebo_c"),Find(35,"j_sako_r","j_sebo_c")];
        arms=[Find(47,"j_ude_a_l","j_sako_l"),Find(48,"j_ude_a_r","j_sako_r")];
    }

    // c0801's +X in j_sebo_c points up the torso. The joint lever is
    // the stock direction from j_sako to j_ude_a in the parent frame.
    internal static Vector3 Lever(int side)=>new(.094006f,.029541f,side==0?.005615f:-.005615f);
    private static float Rise(Gait gait)=>gait switch
    {
        Gait.Idle=>20.6f, Gait.Walk=>28f, Gait.Run=>25.6f, _=>26.3f
    };
    internal void Apply(Clip clip)
    {
        if(clip.Name is "paw_hold" or "direct" or "story")return;
        float from=Rise(clip.From),to=Rise(clip.To);
        bool release=clip.From==Gait.Sprint && clip.To==Gait.Idle;
        bool intro=clip.Name=="full";
        if(clip.Name.StartsWith("walk_strafe_",StringComparison.Ordinal))from=to=22;
        if(clip.Name.StartsWith("jump_",StringComparison.Ordinal))to=12;
        if(clip.Name.StartsWith("fall_",StringComparison.Ordinal))from=to=12;
        if(clip.Name.StartsWith("land_",StringComparison.Ordinal) ||
            clip.Name.StartsWith("heavy_",StringComparison.Ordinal))from=12;
        var rotations=clip.Rotations[(int)Foot.Peet];
        for(int frame=0;frame<clip.Frames;frame++)
        {
            float u=frame/(float)(clip.Frames-1);
            float bias=float.Lerp(from,to,Ease((u-.08f)/.78f));
            // Both clips hand off to a separately fitted paw pose.
            if(release)bias*=1-Ease((frame-3)/24f);
            if(intro)bias*=1-Ease((frame-8)/46f);
            if(bias==0)continue;
            for(int s=0;s<2;s++)
            {
                ref var collar=ref rotations[frame*clip.Stride+collars[s]];
                ref var arm=ref rotations[frame*clip.Stride+arms[s]];
                var ray=Vector3.Normalize(Vector3.Transform(Lever(s),collar));
                var axis=Vector3.Cross(ray,Vector3.UnitX);
                if(axis.LengthSquared()<.0001f)continue;
                float elevation=MathF.Asin(Math.Clamp(ray.X,-1,1))*Deg;
                // A high reach already has lift. Preserve the rhythm,
                // asymmetry and forward/backward sweep of the source.
                float angle=bias*Rad*(1-.64f*Ease((elevation+2)/36));
                var raise=Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis),angle);
                var oldArm=collar*arm;
                collar=Quaternion.Normalize(raise*collar);
                arm=Quaternion.Normalize(Quaternion.Conjugate(collar)*oldArm);
            }
        }
    }

    internal void Embedded(MotionBank bank)
    {
        foreach(var c in bank.Clips.Values)Apply(c);
        Apply(bank.Theatre.Intro);
        foreach(var side in Enum.GetValues<Side>())
        {
            foreach(var role in Enum.GetValues<ActionKey>())Apply(bank.Turns.Get(role,side).Clip);
            int sign=side==Side.Left?1:-1;
            Apply(bank.Jumps.Fall(side));
            foreach(var gait in Enum.GetValues<Gait>())
            {
                if(gait!=Gait.Idle)
                {
                    Apply(bank.Directions.Bend(gait,sign));
                    Apply(bank.Directions.Grade(gait,sign));
                }
                // Walk and run reference the same take-off clip.
                if(gait!=Gait.Walk)Apply(bank.Jumps.Launch(gait,side));
                Apply(bank.Jumps.Land(gait,side,false));
                Apply(bank.Jumps.Land(gait,side,true));
            }
        }
    }
}
