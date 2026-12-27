using System.Numerics;

namespace Kinesis;

// A culled actor has no fresh pose on the first return frame. Reconstruct
// only the light anchors from this flight's measured links and the current
// landing sample. No game pointers, bone writes, or fixed body proportions.
internal sealed class ThunderReentry
{
    internal readonly struct Link(int channel,int parent)
    {
        internal readonly int Channel=channel,Parent=parent;
    }
    // Managed scratch arrays, sized once with the validated channel map.
    internal readonly Vector3[] Positions;
    internal readonly Quaternion[] Orientations;
    internal readonly Link[] Chain;
    private readonly int[] markers;
    private readonly Vector3[] offsets;
    private int measured;
    internal ThunderReentry(Joint[] joints)
    {
        var chain=new List<Link>();
        var index=new Dictionary<string,int>(StringComparer.Ordinal);
        for(int j=0;j<joints.Length;j++)
        {
            var joint=joints[j];
            if(!Midlander.Required(joint.Index))continue;
            int parent=joint.Index==1?-1:index[joint.Parent];
            index.Add(joint.Name,chain.Count);
            chain.Add(new(j,parent));
        }
        Chain=chain.ToArray();
        markers=ThunderBody.Names.Select(name=>index[name]).ToArray();
        offsets=new Vector3[Chain.Length];
        Positions=new Vector3[Chain.Length];
        Orientations=new Quaternion[Chain.Length];
    }
    internal void Reset()=>measured=0;
    internal bool Ready(int serial)=>serial>0 && measured==serial;

    // Offsets are expressed in the parent's rotated frame. Capturing the
    // actual centre-to-centre distance includes the rig's per-bone scale.
    internal bool Measure(int serial,ReadOnlySpan<Vector3> positions,ReadOnlySpan<Quaternion> rotations)
    {
        Reset();
        if(serial<=0 || positions.Length!=Chain.Length || rotations.Length!=Chain.Length)return false;
        for(int i=1;i<Chain.Length;i++)
        {
            int p=Chain[i].Parent;
            var q=rotations[p];
            var line=positions[i]-positions[p];
            if(!(q.LengthSquared() is >.90f and <1.10f && line.LengthSquared()<1.44f))return false;
            offsets[i]=Vector3.Transform(line,Quaternion.Conjugate(Quaternion.Normalize(q)));
        }
        measured=serial;
        return true;
    }
    internal ThunderBody Predict(in StagePose shot,float rigYaw)
    {
        var a=shot.Time.Aerial;
        if(shot.Body.Valid || !a.IsThunder || !a.Exiting || !Ready(a.Serial) || a.Weight<.999f ||
            !(a.Release is >=0 and <.06f) || !float.IsFinite(a.Heading))return default;
        Quaternion orientation;
        if(shot.Photo)
        {
            if(!float.IsFinite(rigYaw))return default;
            orientation=MotionMath.Yaw(MotionMath.Wrap(a.Heading-rigYaw));
        }
        else
        {
            if(!Matrix4x4.Decompose(shot.Root,out _,out var root,out _) ||
               !(root.LengthSquared() is >.90f and <1.10f))return default;
            orientation=Quaternion.Conjugate(Quaternion.Normalize(root))*MotionMath.Yaw(a.Heading);
        }
        Span<Vector3> positions=stackalloc Vector3[Chain.Length];
        Span<Quaternion> rotations=stackalloc Quaternion[Chain.Length];
        positions[0]=Vector3.Transform(a.Offset,orientation);
        rotations[0]=orientation*a.Rotation(Chain[0].Channel);
        for(int i=1;i<Chain.Length;i++)
        {
            var link=Chain[i];
            var q=rotations[link.Parent];
            positions[i]=positions[link.Parent]+Vector3.Transform(offsets[i],q);
            rotations[i]=q*a.Rotation(link.Channel);
        }
        Span<Vector3> samples=stackalloc Vector3[ThunderBody.Count];
        for(int i=0;i<markers.Length;i++)
        {
            samples[i]=positions[markers[i]];
            if(!(samples[i].LengthSquared()<36))return default;
        }
        return ThunderBody.From(samples);
    }
}
