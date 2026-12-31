using System.Numerics;

namespace Kinesis;

// The scene object can represent positive per-axis scales but not shear.
// Preserve the full matrix in the independent renderer when decomposition
// would noticeably distort a prop. Thrown tools scale almost to zero.
internal readonly record struct PropMount(Vector3 Position,Quaternion Rotation,Vector3 Scale,float Opacity)
{
    internal static bool Take(in StagePose pose,out PropMount mount)
    {
        mount=default;
        return Scene.TryStaffTransform(pose,out var matrix) &&
            FromMatrix(matrix,pose.Time.Aerial.Opacity,.1f,out mount);
    }
    internal static bool FromMatrix(in Matrix4x4 m,float alpha,float minimum,out PropMount mount)
    {
        mount=default;
        if(!(alpha is >0 and <=1.001f) || !Matrix4x4.Decompose(m,out var s,out var q,out var p) ||
            !(s.X>minimum && s.Y>minimum && s.Z>minimum && s.X<5 && s.Y<5 && s.Z<5 &&
              q.LengthSquared() is >.985f and <1.015f && p.LengthSquared()<1e10f))return false;
        var r=Quaternion.Normalize(q);
        var delta=m-(Matrix4x4.CreateScale(s)*Matrix4x4.CreateFromQuaternion(r)*Matrix4x4.CreateTranslation(p));
        float error=delta.M11*delta.M11+delta.M12*delta.M12+delta.M13*delta.M13
                   +delta.M21*delta.M21+delta.M22*delta.M22+delta.M23*delta.M23
                   +delta.M31*delta.M31+delta.M32*delta.M32+delta.M33*delta.M33;
        if(!(error<.0001f))return false;
        mount=new(p,r,s,Math.Clamp(alpha,0,1));
        return true;
    }
}

internal enum PropLoad { Waiting, Ready, Failed }

// A single owner. Neither guest actors nor an equipment slot enter this API.
internal interface IPropHost
{
    Guid Collection();
    Dictionary<string,string>? Prepare();
    string Resolve(string path);
    bool Register(Guid id,Dictionary<string,string> files);
    bool Remove(Guid id);
    bool Spawn(PropBatch batch);
    PropLoad Place(PropBatch batch);
    bool FollowStaff(PropBatch batch,in PropMount mount)=>false;
    void Destroy();
    void Note(string message);
}

internal sealed class PropSession
{
    private readonly IPropHost host;
    private readonly Scene? scene;
    private readonly PropBatch[] windows;
    private readonly string[] paths;
    private PropBatch? active;
    private Guid lease;
    private bool spawned,visible,photo,asleep,preparing;
    private long created,checkAt;
    private int serial,cycle;
    private Dictionary<string,string>? files,mapped;
    private string? notice;
    private long staffPass,placedStamp;
    private bool followFailed;
    private int attempts,followed;
    private float peakShift;

    internal PropSession(IPropHost host,Performance? show=null)
    {
        this.host=host;
        if(show is {HasStaff:false})
        {
            scene=new(show);
            windows=PropBatch.Windows(show);
            paths=PropArchive.PathsFor(show);
        }
        else
        {
            windows=[new PropBatch()];
            paths=StaffArchive.Paths;
        }
    }
    private PropBatch? Select(in PerformanceTime t)
    {
        if(!t.Valid)return null;
        if(scene==null)return t.Aerial.Active?windows[0]:null;
        foreach(var batch in windows)if(batch.Contains(t))return batch;
        return null;
    }
    private bool Same(in StagePose pose,PropBatch? batch)=>batch!=null && active==batch && pose.Photo==photo &&
        (scene==null?pose.Time.Aerial.Serial==serial:pose.Time.Serial==serial && pose.Time.Cycle==cycle);
    internal bool Owns(in StagePose pose)=>visible && Same(pose,Select(pose.Time));
    // Update owns registration, loading, visibility and release. Hand out a
    // single-use ticket only for an already visible, local riding staff.
    // Do not even consult the session from a foreign animation thread.
    internal readonly record struct StaffTicket(PropSession? Session,int Thread,long Pass)
    {
        internal bool Commit(in StagePose pose)=>Session!=null && Thread==Environment.CurrentManagedThreadId &&
            Session.Follow(Pass,pose);
    }
    internal StaffTicket ArmStaff()
    {
        if(scene!=null || photo || !visible || !spawned || active==null || followFailed)return default;
        if(attempts<60)attempts++;
        return new(this,Environment.CurrentManagedThreadId,++staffPass);
    }
    private bool Follow(long pass,in StagePose pose)
    {
        if(pass!=staffPass || pose.Stamp<=placedStamp || pose.Photo || pose.Time.Aerial.IsThunder ||
            active==null || !Owns(pose) || !PropMount.Take(pose,out var mount))return false;
        staffPass++;
        // A failed refresh must never interrupt the pose mixer. Defer any
        // teardown and fallback to the next normal framework update.
        try
        {
            if(host.FollowStaff(active,mount))
            {
                if(attempts<=60)
                {
                    followed++;
                    peakShift=Math.Max(peakShift,Vector3.Distance(active.Poses[0].Position,mount.Position));
                }
                return true;
            }
        }
        catch(Exception){ }
        followFailed=true;
        return false;
    }
    private void Report(string text)
    {
        if(text==notice)return;
        notice=text;
        host.Note(text);
    }
    private bool Matches()
    {
        if(mapped==null || active==null || mapped.Count!=active.Paths.Length)return false;
        foreach(var path in active.Paths)
            if(!mapped.TryGetValue(path,out var file) || !Path.IsPathFullyQualified(file) ||
               !string.Equals(file,host.Resolve(path),StringComparison.OrdinalIgnoreCase))return false;
        return true;
    }
    private void Release()
    {
        staffPass++;followFailed=false;
        attempts=followed=0;peakShift=0;
        visible=false;mapped=null;
        if(spawned)
        {
            spawned=false;
            try{host.Destroy();}
            catch(Exception e){Report("scene release "+e.GetType().Name);}
        }
        if(lease==Guid.Empty)return;
        // Only our unique tag on the collection where we acquired it.
        try{if(host.Remove(lease))lease=Guid.Empty;}
        catch(Exception e){Report("temporary removal "+e.GetType().Name);}
    }
    internal void Stop()
    {
        Release();
        active=null;serial=cycle=0;photo=asleep=preparing=false;checkAt=created=0;
    }
    private void Fallback(string why)
    {
        Release();asleep=true;Report("independent renderer: "+why);
    }
    internal void Warm()
    {
        if(spawned)Stop();
        if(asleep || files!=null)return;
        try
        {
            if(!preparing && host.Collection()==Guid.Empty){Fallback("no active temporary collection");return;}
            preparing=true;
            files=host.Prepare();
        }
        catch(Exception e){Fallback("preparation "+e.GetType().Name);}
    }
    internal void Tick(in StagePose measured,long now,PerformanceTime presenting=default)
    {
        staffPass++;
        if(followFailed){Fallback("staff refresh unavailable");return;}
        if(attempts==60)
        {
            attempts++;
            host.Note($"post-pose staff refresh {followed}/60, peak placement delta={peakShift*100:F1} cm");
        }
        placedStamp=measured.Stamp;
        var pose=measured;
        float wristFrame=-1;
        if(presenting.Valid)
        {
            var sample=measured.Time;
            if(scene==null || !sample.Valid || !sample.Loop || !presenting.Loop ||
               presenting.Serial!=sample.Serial || presenting.Cycle!=sample.Cycle ||
               MathF.Abs(presenting.Frame-sample.Frame)>8.5f)
            {Stop();return;}
            wristFrame=sample.Frame;
            pose=measured with {Time=presenting};
        }
        var t=pose.Time;
        var batch=Select(t);
        if(batch==null){Stop();return;}
        if(active!=null && !Same(pose,batch))Stop();
        if(active==null)
        {
            active=batch;photo=pose.Photo;
            serial=scene==null?t.Aerial.Serial:t.Serial;cycle=t.Cycle;
        }
        if(asleep)return;
        try
        {
            if(!batch.Sample(scene,pose,wristFrame)){Stop();return;}
            if(!spawned)
            {
                if(lease!=Guid.Empty){Fallback("waiting for previous removal");return;}
                if(files==null)Warm();
                if(asleep || files==null)return;
                var id=host.Collection();
                if(id==Guid.Empty){Fallback("no active temporary collection");return;}
                if(files.Count!=paths.Length){Fallback("incomplete private set");return;}
                mapped=new(batch.Paths.Length,StringComparer.Ordinal);
                foreach(var path in batch.Paths)
                {
                    if(!files.TryGetValue(path,out var dest) || !Path.IsPathFullyQualified(dest) ||
                       !string.Equals(host.Resolve(path),path,StringComparison.OrdinalIgnoreCase))
                    {Fallback("path already in use");return;}
                    mapped.Add(path,dest);
                }
                // Record ownership before calling the provider. Even a provider
                // that throws after accepting a registration can be cleaned up.
                lease=id;
                if(!host.Register(id,mapped) || !Matches()){Fallback("resource resolution");return;}
                created=now;checkAt=now+1250;
                spawned=true;
                if(!host.Spawn(batch)){Fallback("scene creation");return;}
            }
            if(now>=checkAt)
            {
                checkAt=now+1250;
                if(host.Collection()!=lease || !Matches()){Fallback("temporary mapping changed");return;}
            }
            var state=host.Place(batch);
            if(state==PropLoad.Failed || (state!=PropLoad.Ready && (visible || now-created>=1800)))
            {Fallback("scene not ready");return;}
            if(state==PropLoad.Ready && !visible)
            {
                visible=true;
                Report($"scene ready, {batch.Paths.Length} temporary files, photo={photo}, load={now-created}ms"+
                    (scene==null?"":$", models={batch.Models.Length}, cycle={cycle}"));
            }
        }
        catch(Exception e){Fallback("local scene "+e.GetType().Name);}
    }
}
