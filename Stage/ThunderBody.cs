using System.Numerics;

namespace Kinesis;

// Captured AFTER the pose has been applied. Positions use the same local
// space as a prop grip. The renderer never retains a pointer to a bone.
internal readonly record struct ThunderBody(
    Vector3 Hip,Vector3 Neck,Vector3 Head,Vector3 LeftShoulder,Vector3 RightShoulder,
    Vector3 LeftElbow,Vector3 RightElbow,Vector3 LeftHand,Vector3 RightHand,
    Vector3 LeftKnee,Vector3 RightKnee,Vector3 LeftFoot,Vector3 RightFoot)
{
    internal static readonly string[] Names =
        ["j_kosi","j_kubi","j_kao","j_ude_a_l","j_ude_a_r","j_ude_b_l","j_ude_b_r",
         "j_te_l","j_te_r","j_asi_b_l","j_asi_b_r","j_asi_d_l","j_asi_d_r"];
    internal const int Count=13;
    internal bool Valid=>Vector3.DistanceSquared(Hip,Neck) is >.015f and <2.25f;
    internal static bool Needed(in AerialFrame a)=>a.IsThunder && a.Active &&
        (a.Exiting?a.Release<.54f:a.Age<=ThunderClock.Vanish);
    internal static ThunderBody From(ReadOnlySpan<Vector3> p)=>
        new(p[0],p[1],p[2],p[3],p[4],p[5],p[6],p[7],p[8],p[9],p[10],p[11],p[12]);
    internal ThunderBody Transform(in Matrix4x4 m)=>
        new(Vector3.Transform(Hip,m),Vector3.Transform(Neck,m),Vector3.Transform(Head,m),
            Vector3.Transform(LeftShoulder,m),Vector3.Transform(RightShoulder,m),
            Vector3.Transform(LeftElbow,m),Vector3.Transform(RightElbow,m),
            Vector3.Transform(LeftHand,m),Vector3.Transform(RightHand,m),
            Vector3.Transform(LeftKnee,m),Vector3.Transform(RightKnee,m),
            Vector3.Transform(LeftFoot,m),Vector3.Transform(RightFoot,m));
}
