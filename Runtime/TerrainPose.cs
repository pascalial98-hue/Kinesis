// SPDX-License-Identifier: AGPL-3.0-or-later
// 2026-12-19. SweetPie Motion local-pose adaptation of hbyunjoe's FootIk
// through Living World 0.1.2.0. See NOTICE.md. No game state in this file.
using System.Numerics;
namespace Kinesis;

[Serializable]
public sealed class TerrainOptions
{
    public bool Body=true, Ik=true, Walk=true, Stairs=true, NaturalKnee=true, Standing=true;
    public bool Others=false, Models=true;
    public float Skirt=.8f, Roll=1f, Settle=.25f, MaxStep=.75f;
    internal void Clamp()
    {
        static float Safe(float x,float a,float b,float fallback)=>float.IsFinite(x)?Math.Clamp(x,a,b):fallback;
        Skirt=Safe(Skirt,0,1,.8f);Roll=Safe(Roll,0,1.5f,1);
        Settle=Safe(Settle,.06f,.4f,.25f);MaxStep=Safe(MaxStep,.2f,1,.75f);
    }
}

// Indexed by actual skeleton index. Both layers stage here, each changed
// channel goes to the animation host once. Index zero is never writable.
internal sealed class PoseEdits
{
    internal const int Limit=1024;
    internal readonly BonePose[] Values=new BonePose[Limit];
    internal readonly bool[] Dirty=new bool[Limit], Translate=new bool[Limit];
    internal readonly int[] Keys=new int[Limit];
    internal int Count {get;private set;}
    internal void Begin()
    {
        for(int k=0;k<Count;k++)Dirty[Keys[k]]=Translate[Keys[k]]=false;
        Count=0;
    }
    internal void Put(int j,BonePose value,bool move=false)
    {
        if(j<1||j>=Limit)return;
        if(!Dirty[j])Keys[Count++]=j;
        Dirty[j]=true;Values[j]=value;Translate[j]|=move;
    }
    internal bool Valid(int n)
    {
        for(int k=0;k<Count;k++)
        {
            int j=Keys[k];var v=Values[j];
            if(j>=n || !(v.Rotation.LengthSquared() is >.999f and <1.001f) ||
                (Translate[j] && !(v.Offset.LengthSquared()<4)))return false;
        }
        return true;
    }
}

internal readonly record struct TerrainTransform(Vector3 P,Quaternion R,Vector3 S)
{
    internal TerrainTransform Child(BonePose x,Vector3 scale)=>new(P+Vector3.Transform(x.Offset*S,R),
        Quaternion.Normalize(R*x.Rotation),S*scale);
    internal bool Valid=>float.IsFinite(P.LengthSquared()+S.LengthSquared()) &&
        R.LengthSquared() is >.995f and <1.005f && S.X is >.01f and <25f &&
        S.Y is >.01f and <25f && S.Z is >.01f and <25f;
}

internal readonly record struct TerrainHit(float Height,Vector3 Normal);
internal interface ITerrainProbe
{
    TerrainHit Sample(int point,Vector3 at,float rootY,float agreement);
}

// Bone lengths and transforms come from this rig, including C+ scale, the
// ankle helper chain and the direction actually displayed during a pivot.
internal sealed class TerrainRig
{
    internal readonly record struct Leg(int Hip,int Knee,int Foot,int Toe,int Front,int Side);
    internal readonly Leg[] Legs;
    internal readonly int Waist;
    internal readonly int[] Path;
    internal readonly int[] Parents;
    internal readonly BonePose[] Local;
    internal readonly Vector3[] Scale;
    internal readonly TerrainTransform[] Model;
    private readonly BonePose[] source;
    private readonly PoseEdits previous=new();
    // A distant or paused actor can skip pose sampling. Do not integrate
    // a previous terrain adjustment into itself on such frames.
    internal BonePose Original(int j,BonePose live)
    {
        if(!previous.Dirty[j])return live;
        var back=previous.Values[j];
        if(Math.Abs(Quaternion.Dot(live.Rotation,back.Rotation))>.9999999f &&
            Vector4.DistanceSquared(new(live.Rotation.X,live.Rotation.Y,live.Rotation.Z,live.Rotation.W),
                new(back.Rotation.X,back.Rotation.Y,back.Rotation.Z,back.Rotation.W))<1e-12f)
            live.Rotation=source[j].Rotation;
        if(previous.Translate[j]&&Vector3.DistanceSquared(live.Offset,back.Offset)<1e-12f)
            live.Offset=source[j].Offset;
        return live;
    }
    internal void Forget()=>previous.Begin();
    internal void Remember(PoseEdits final)
    {
        previous.Begin();
        for(int k=0;k<final.Count;k++)
        {
            int j=final.Keys[k];source[j]=Local[j];
            previous.Put(j,final.Values[j],final.Translate[j]);
        }
    }
    internal float Length,Ankle;
    private TerrainRig(Leg[] legs,int waist,int[] parents,int[] path)
    {
        Legs=legs;Waist=waist;Parents=parents;Path=path;
        source=new BonePose[parents.Length];Local=new BonePose[parents.Length];Scale=new Vector3[parents.Length];Model=new TerrainTransform[parents.Length];
    }
    internal static TerrainRig? Bind(string?[] names,int[] parents)
    {
        if(names.Length!=parents.Length||names.Length is <10 or >PoseEdits.Limit||names[0]!="n_root"||parents[0]>=0)return null;
        int Find(string name)=>Array.IndexOf(names,name);
        int waist=Find("n_hara");
        if(waist<=0||parents[waist]!=0)return null;
        var use=new bool[parents.Length];
        bool Chain(int j,int ancestor)
        {
            if(j<1||ancestor<0||j<=ancestor)return false;
            for(int depth=0;depth<64;depth++)
            {
                use[j]=true;
                if(j==ancestor)return true;
                int p=parents[j];if(p<0||p>=j)return false;j=p;
            }
            return false;
        }
        var legs=new Leg[2];
        for(int f=0;f<2;f++)
        {
            string side=f==0?"_l":"_r";
            int hip=Find("j_asi_a"+side),knee=Find("j_asi_b"+side),ankle=Find("j_asi_d"+side),toe=Find("j_asi_e"+side);
            if(!Chain(toe,ankle)||!Chain(ankle,knee)||!Chain(knee,hip)||!Chain(hip,waist)||!Chain(waist,0))return null;
            legs[f]=new(hip,knee,ankle,toe,-1,-1);
        }
        // Add stair clearance only to unambiguous native roots directly on this
        // pelvis. Unknown or duplicated outfit chains stay entirely game-owned.
        int pelvis=Find("j_kosi");
        bool knownPelvis=pelvis>waist && parents[pelvis]==waist && Array.LastIndexOf(names,"j_kosi")==pelvis;
        for(int f=0;f<2;f++)
        {
            int Cloth(string name)
            {
                if(!knownPelvis)return -1;
                string key=name+(f==0?"_l":"_r");
                int j=Find(key);
                if(j<=pelvis||use[j]||parents[j]!=pelvis||Array.LastIndexOf(names,key)!=j)return -1;
                return Chain(j,waist)?j:-1;
            }
            legs[f]=legs[f] with {Front=Cloth("j_sk_f_a"),Side=Cloth("j_sk_s_a")};
        }
        return new(legs,waist,parents,Enumerable.Range(0,use.Length).Where(j=>use[j]).ToArray());
    }
    internal bool Compose(TerrainTransform root)
    {
        if(!root.Valid)return false;
        foreach(int j in Path)
        {
            int p=Parents[j];var x=Local[j];
            if(!(x.Rotation.LengthSquared() is >.88f and <1.12f))return false;
            Model[j]=(p<0?root:Model[p]).Child(x,Scale[j]);
            if(!Model[j].Valid)return false;
        }
        return true;
    }
    internal bool Reference()
    {
        if(!Compose(new(default,Quaternion.Identity,Vector3.One)))return false;
        Length=Ankle=0;
        foreach(var l in Legs)
        {
            Length+=.5f*(Vector3.Distance(Model[l.Hip].P,Model[l.Knee].P)+Vector3.Distance(Model[l.Knee].P,Model[l.Foot].P));
            Ankle+=.5f*Model[l.Foot].P.Y;
        }
        return Length is >.05f and <4 && Math.Abs(Ankle)<.5f*Length;
    }
    internal void Turn(PoseEdits dst,int j,Quaternion cumulative,Quaternion delta)
    {
        if(j<1)return;
        var parent=Model[Parents[j]].R;
        var x=Local[j];
        x.Rotation=Quaternion.Normalize(Quaternion.Conjugate(cumulative*parent)*delta*Model[j].R);
        dst.Put(j,x);
    }
}

internal sealed class TerrainPose
{
    private readonly FootPlan plan=new();
    private readonly Vector3[] prev=new Vector3[2];
    private readonly float[] correction=new float[2],velocity=new float[2];
    private readonly StepState path=new();
    private readonly Quaternion[] residual=new Quaternion[2*5];
    private bool easing;
    // Limit the IK residual only. Leg corrections use joint space. Store a
    // garment lift in its parent's space so the solver does not smooth the
    // fabric's own change of orientation between two samples.
    private void EaseCorrections(TerrainRig rig,PoseEdits edits,float dt)
    {
        if(!easing && path.Weight==0 && speed<.3f)return;
        bool pending=false;
        for(int f=0;f<2;f++)
        {
            var leg=rig.Legs[f];
            for(int i=0;i<5;i++)
            {
                int j=i switch{0=>leg.Hip,1=>leg.Knee,2=>leg.Foot,3=>leg.Front,_=>leg.Side};
                if(j<1)continue;
                var basis=rig.Local[j];
                bool cloth=i>=3;
                var goal=Quaternion.Identity;
                if(edits.Dirty[j])
                {
                    var inverse=Quaternion.Conjugate(basis.Rotation);
                    var applied=edits.Values[j].Rotation;
                    goal=Quaternion.Normalize(cloth?applied*inverse:inverse*applied);
                }
                ref var old=ref residual[f*5+i];
                if(!easing)old=Quaternion.Identity;
                float dot=Math.Clamp(Math.Abs(Quaternion.Dot(old,goal)),0,1);
                float radians=dot<.999999f?2*MathF.Acos(dot):0;
                float max=(i==1?10.5f:i==0?8.6f:7.5f)*dt;
                if(radians>max)
                {
                    goal=Quaternion.Normalize(Quaternion.Slerp(old,goal,max/radians));
                    basis.Rotation=Quaternion.Normalize(cloth?goal*basis.Rotation:basis.Rotation*goal);
                    edits.Put(j,basis);pending=true;
                }
                old=goal;
            }
        }
        easing=pending||path.Weight>0||speed>=.3f;
    }
    internal readonly StairFoot[] Stance=[new(),new()];
    private bool havePosition;
    private float pelvis,pelvisRate,missingFloor;
    internal float FlightWeight=>path.Weight;
    internal float Grade=>path.Slope;
    private float speed,grade;
    private Vector3 position;
    private bool sample;
    internal float Shift {get;private set;}
    internal float Lift {get;private set;}
    internal int Steps=>path.Steps;
    internal void Clear()
    {
        foreach(var foot in Stance)foot.Reset();
        easing=false;path.Reset();missingFloor=pelvis=pelvisRate=0;havePosition=sample=false;plan.Reset();speed=grade=Shift=Lift=0;Array.Clear(correction);Array.Clear(velocity);
    }
    private static float XZ(Vector3 x)=>MathF.Sqrt(x.X*x.X+x.Z*x.Z);
    internal bool Apply(TerrainRig rig,TerrainTransform root,Vector3 p,float external,float dt,
        TerrainOptions opt,ITerrainProbe probe,PoseEdits result,bool standingOnly=false,float padHeight=float.NaN,TerrainGait gait=default)
    {
        result.Begin();Lift=Shift=0;
        if(!opt.Body||(!opt.Ik&&!opt.Stairs)||!(dt is >0 and <=.15f)||
            !float.IsFinite(p.LengthSquared()+external)||!rig.Compose(root)||
            Vector3.Transform(Vector3.UnitY,root.R).Y<.995f)
        { Clear();return false; }
        var m=rig.Model;
        float length=rig.Length*root.S.Y;
        if(standingOnly)
        {
            foreach(var l in rig.Legs)
                if(m[l.Hip].P.Y-m[l.Foot].P.Y<length*.78f ||
                   Math.Abs(m[l.Foot].P.Y-root.P.Y-rig.Ankle*root.S.Y)>length*.12f)
                {Clear();return false;}
        }
        var delta=p-position;
        if(!havePosition || XZ(delta)>Math.Max(1.25f,dt*14)||Math.Abs(delta.Y)>opt.MaxStep)
        {Clear();havePosition=true;delta=default;}
        speed+=(XZ(delta)/dt-speed)*MotionMath.Damp(dt,.1f);
        if(XZ(delta)>.005f)grade+=(Math.Min(1.5f,Math.Abs(delta.Y)/XZ(delta))-grade)*MotionMath.Damp(dt,.25f);
        position=p;
        float stair=path.Update(p,external,dt,opt,probe,gait);
        float moving=LegIk.SmoothStep(.3f,1,speed);
        float agree=.02f*(1-LegIk.SmoothStep(.03f,.08f,grade));
        var main=opt.Ik?probe.Sample(0,p,p.Y,agree):new TerrainHit(p.Y,Vector3.UnitY);
        // Do not throw away a verified flight at a seam between two
        // colliders. Bridge only a short miss of the centre ray, while
        // still requiring independent foot and profile samples.
        if(!float.IsFinite(main.Height))
        {
            missingFloor+=dt;
            if(missingFloor>.055f||!sample||!path.Fitted||path.Weight<.8f)
            {Clear();return false;}
            main=new TerrainHit(p.Y,Vector3.UnitY);
        }
        else missingFloor=0;
        if(Math.Abs(main.Height-p.Y)>.25f){Clear();return false;}
        var input=new FootPlan.Input{Eligible=opt.Ik,SpeedWeight=1-moving,
            Moving=opt.Walk?moving:0,GRoot=main.Height,GRootSeen=main.Height,Roll=opt.Roll,
            X=stair,Applied=stair,MaxLift=.65f*length,MaxDrop=.4f*length,Dt=dt};
        // An authored hop must keep its height. The in-place contact solver
        // supplies the lowest Peet pad, independently of this layer's offset.
        float grounded=float.IsFinite(padHeight)?1-LegIk.SmoothStep(.028f,.105f,padHeight):1;
        for(int f=0;f<2 && opt.Ik;f++)
        {
            var l=rig.Legs[f];
            var h=m[l.Hip].P;var k=m[l.Knee].P;var a=m[l.Foot].P;var t=m[l.Toe].P;
            var heel=probe.Sample(1+f*2,a,p.Y,agree);var toe=probe.Sample(2+f*2,t,p.Y,agree);
            var dir=t-a;dir.Y=0;float span=dir.Length();
            float side=span>.001f?LegIk.SideRise(heel.Normal,LegIk.Right(dir/span)):0;
            var ft=new FootPlan.Foot{Valid=float.IsFinite(heel.Height),GHeel=heel.Height,GToe=toe.Height,
                Span=span,Speed=sample?XZ(a-prev[f])/dt:float.NaN,Side=side,
                Up=(a.Y-root.P.Y-rig.Ankle*root.S.Y)/length,HipDy=h.Y-a.Y,HipDh=XZ(h-a),
                LegLen=Vector3.Distance(h,k)+Vector3.Distance(k,a)};
            prev[f]=a;
            if(f==0)input.L=ft;else input.R=ft;
        }
        if(missingFloor>0&&!input.L.Valid&&!input.R.Valid){Clear();return false;}
        bool first=!sample;
        sample=opt.Ik;
        if(!opt.Ik)plan.Reset();
        if(!opt.Ik||!opt.Walk||!opt.Stairs)foreach(var foot in Stance)foot.Reset();
        plan.Update(input,out var output);
        // Stair smoothing cancels the body's vertical jump even in the
        // airborne portion of a run. Only the support correction fades.
        float flight=path.Weight;
        // Keep knee clearance independent of the alternating support foot
        // and of the airborne phase in running cycles.
        float clearance=opt.Ik&&opt.Walk?-.034f*length*Math.Clamp(Math.Abs(path.Slope)*2,0,1):0;
        LegIk.Spring(ref pelvis,ref pelvisRate,clearance*flight,4.74f/.17f,dt);
        Shift=stair+pelvis+plan.Drop*grounded*(1-flight);
        if(!opt.Ik)Shift=stair;
        if(Math.Abs(Shift)>.0001f)
        {
            var w=rig.Local[rig.Waist];var parent=m[rig.Parents[rig.Waist]];
            w.Offset+=Vector3.Transform(Vector3.UnitY*Shift,Quaternion.Conjugate(parent.R))/parent.S;
            result.Put(rig.Waist,w,true);
        }
        for(int f=0;f<2 && opt.Ik;f++)
        {
            // A simultaneous change of both ground hits and the root can
            // otherwise fold a knee by a whole stair height in one frame.
            float goal=f==0?output.ShiftL:output.ShiftR;
            if(first)correction[f]=velocity[f]=0;
            LegIk.Spring(ref correction[f],ref velocity[f],goal,4.74f/.069f,dt);
            float shift=correction[f]*grounded;
            float pitch=(f==0?output.PitchL:output.PitchR)*grounded;
            float side=(f==0?output.SideL:output.SideR)*grounded;

            var l=rig.Legs[f];
            var hip=m[l.Hip].P;var knee=m[l.Knee].P;var ankle=m[l.Foot].P;
            var dir=m[l.Toe].P-ankle;
            Vector3 adjust=new(0,shift,0);
            if(opt.Walk&&opt.Stairs)
            {
                var step=Stance[f];
                var extra=step.Solve(f,p,ankle,m[l.Toe].P,hip,root.S.Y,
                    f==0?input.L:input.R,path,Shift,dt,gait,probe);
                float w=step.Weight;
                adjust=Vector3.Lerp(adjust,extra,w);pitch*=1-w;side*=1-w;
            }
            if(adjust.LengthSquared()<1e-6f&&Math.Abs(pitch)<.002f&&Math.Abs(side)<.003f)continue;
            // The waist can be bent or turned relative to the supporting
            // leg. Use the animated bend plane when it is well defined.
            var axis=ankle-hip;
            var bend=knee-hip-axis*(Vector3.Dot(knee-hip,axis)/Math.Max(axis.LengthSquared(),1e-7f));
            var facing=bend.LengthSquared()>.0004f?Vector3.Normalize(bend):Vector3.Transform(Vector3.UnitZ,m[rig.Waist].R);
            if(!LegIk.Solve(hip,knee,ankle,ankle+adjust,facing,
                out var q1,out var q2,out _,out _,opt.NaturalKnee))continue;
            var total=q2*q1;
            rig.Turn(result,l.Hip,Quaternion.Identity,q1);
            rig.Turn(result,l.Knee,q1,total);
            rig.Turn(result,l.Foot,total,LegIk.Tilt(dir,pitch,side));
            if(opt.Skirt>0 && MathF.Abs(q1.W)<.9997f)
            {
                rig.Turn(result,l.Front,Quaternion.Identity,Quaternion.Slerp(Quaternion.Identity,q1,opt.Skirt));
                rig.Turn(result,l.Side,Quaternion.Identity,Quaternion.Slerp(Quaternion.Identity,q1,opt.Skirt*.5f));
            }
            Lift=Math.Max(Lift,Math.Abs(adjust.Y));
        }
        if(opt.Ik&&opt.Stairs&&opt.Walk)EaseCorrections(rig,result,dt);
        else easing=false;
        if(!result.Valid(rig.Parents.Length)){Clear();result.Begin();return false;}
        return true;
    }
}
