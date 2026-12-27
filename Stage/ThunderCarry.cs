using System.Numerics;

namespace Kinesis;

// A fully transparent character may stop receiving animation callbacks.
// The lightning only needs the last fitted root and the measured actor
// position. Do not sample or write bones on a culled body.
internal struct ThunderCarry
{
    private VeilTarget owner;
    private int flight;
    private Matrix4x4 root;
    private Vector3 anchor;
    private Quaternion pelvis;
    private ThunderBody departure;
    private static Vector3 Position(in FrameInput f)=>new(f.Position.X,f.Height,f.Position.Y);

    internal void Bind(VeilTarget target,in AnimationFrame frame,in StagePose shot)
    {
        this=default;
        if(!target.Valid || !frame.Aerial.IsThunder || !frame.Active || !frame.Input.Valid ||
            !shot.Time.Matches(frame) || (target.Slot!=0)!=shot.Photo || shot.Stamp==0)return;
        root=shot.Root;
        anchor=Position(frame.Input);
        if(!float.IsFinite(root.Translation.LengthSquared()))return;
        owner=target;flight=frame.Aerial.Serial;
        // Retain the committed pose qualification for the local footfall
        // filter while rendering a culled body. Never invent a rotation.
        pelvis=shot.Pelvis;
        departure=shot.Body;
    }

    internal readonly bool Continue(VeilTarget target,in AnimationFrame frame,long stamp,out StagePose pose,
        ThunderReentry? recovery=null)
    {
        pose=default;
        if(!owner.Valid || target!=owner || !frame.Active || !frame.Aerial.IsThunder ||
           frame.Aerial.Serial!=flight || !frame.Input.Valid || frame.State.Group==Branch.Jump ||
           frame.Input.Jump.Known || frame.Aerial.Exiting && frame.Aerial.Release>=.06f)return false;
        var next=root;
        next.Translation=root.Translation+(Position(frame.Input)-anchor);
        pose=new(PerformanceTime.At(frame),next,default,default,stamp,Pelvis:pelvis,Photo:target.Slot!=0);
        if(!frame.Aerial.Exiting && frame.Aerial.Age<.26f)
            pose=pose with {Body=departure};
        else if(frame.Aerial.Exiting && recovery!=null)
            pose=pose with {Body=recovery.Predict(pose,frame.Input.RigYaw)};
        return true;
    }
}
