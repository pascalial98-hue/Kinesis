// SPDX-License-Identifier: AGPL-3.0-or-later
// Adapted 2026-12-19 from Living World / Lightwarden (C) 2026 hbyunjoe.
// This layer owns no hook. World reads and pose edits share the motion tick.
using System.Diagnostics;
using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using FFXIVClientStructs.Havok.Animation.Rig;
using Human=FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Human;
using CharacterBase=FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase;
using SceneType=FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;
using GameKind=FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind;
using Transform=FFXIVClientStructs.Havok.Common.Base.Math.QsTransform.hkQsTransformf;

namespace Kinesis;

internal sealed unsafe class TerrainLayer(IPluginLog log)
{
    private readonly TerrainCompatibility compatibility=new();
    private readonly WorldGround world=new(log);
    private readonly List<Vector3> points=new(11);
    private readonly List<(int Index,float Distance)> nearest=new();
    private readonly Dictionary<nint,Actor> actors=new();
    private readonly List<nint> expired=new(11);
    private readonly PoseEdits result=new();
    private TerrainOptions options=new();
    private long tick,issued,waitUntil,nextLog;
    private int thread;
    private bool failed;
    private string? lastStatus;
    private float dt;
    private nint player;
    private uint territory;
    internal bool Pending {get;private set;}
    internal string Status {get;private set;}="等待角色";
    internal int Adjusted,Rays,UsedModels;
    internal long Samples,Changes,FlightSamples;
    internal int Plants,Predictions;
    internal float Shift,Lift;
    internal int Count=>actors.Count;
    internal int Pieces=>world.Pieces;

    internal sealed class Actor(TerrainLayer layer) : ITerrainProbe
    {
        internal ushort Index;
        internal uint Entity;
        internal nint Draw,Skeleton,Pose,Definition,Bones;
        internal long Tick,Last;
        internal TerrainRig? Rig;
        internal readonly TerrainPose Fit=new();
        private readonly Vector3[] at=new Vector3[15];
        private readonly TerrainHit[] hit=new TerrainHit[15];
        private readonly long[] fresh=new long[15];
        internal void Reset()
        {
            Fit.Clear();Rig?.Forget();Array.Clear(fresh);Last=0;
        }
        public TerrainHit Sample(int point,Vector3 p,float rootY,float agreement)
        {
            Vector3 location=new(p.X,rootY,p.Z);
            if(!float.IsFinite(location.LengthSquared()))return new(float.NaN,Vector3.UnitY);
            if(fresh[point]==0||layer.tick-fresh[point]>=30||
                Vector3.DistanceSquared(location,at[point])>.0001f)
            {
                float y=float.NaN;var normal=Vector3.UnitY;
                if(BGCollisionModule.RaycastMaterialFilter(location+Vector3.UnitY*.9f,-Vector3.UnitY,out var h,1.6f)
                    && float.IsFinite(h.Point.Y))
                {
                    y=h.Point.Y;
                    Vector3 v=h.Normal;
                    if(float.IsFinite(v.LengthSquared())&&v.Y>.5f)normal=Vector3.Normalize(v);
                }
                hit[point]=new(y,normal);at[point]=location;fresh[point]=layer.tick;layer.Rays++;
            }
            var value=hit[point];
            if(point!=0 && layer.options.Models && float.IsFinite(value.Height) &&
                layer.world.Ground(p.X,p.Z,value.Height,out float height,out var n))
            {
                layer.UsedModels++;
                if(Math.Abs(height-value.Height)>agreement)value=new(height,n);
            }
            return value;
        }
    }
    internal void Reset()
    {
        Pending=false;actors.Clear();points.Clear();player=0;territory=0;
        Adjusted=Rays=UsedModels=0;Shift=Lift=0;
    }
    private void Suspend(string why,IDataManager data)
    {
        Reset();Status=why;
        if(lastStatus!=why)
        {
            lastStatus=why;
            log.Information($"Kinesis terrain paused: {why}");
        }
        world.Frame(false,false,0,points,data);
    }
    internal void Fault(Exception ex)
    {
        Reset();failed=true;Status="地面解算已暂停，请检查日志";
        log.Error(ex,"Kinesis terrain pass paused. Retaining base motion.");
    }
    internal void Frame(IDalamudPluginInterface pi,IDataManager data,TerrainOptions config,
        nint local,uint zone,float delta,bool allowed)
    {
        Pending=false;
        if(failed)return;
        if(!config.Body||!(config.Ik||config.Stairs)){Suspend("已关闭",data);return;}
        if(!allowed||local==0||zone==0||!(delta is >0 and <=.15f))
        {Suspend("等待日常地面状态",data);return;}
        if(!compatibility.Ready(pi)){Suspend(compatibility.Reason??"客户端核对中",data);return;}
        if(config.Ik && BGCollisionModule.Addresses.RaycastMaterialFilter.Value==0)
        {Suspend("碰撞查询不可用",data);return;}
        var now=Environment.TickCount64;
        if(local!=player||zone!=territory)
        {
            Suspend("等待场景稳定",data);
            player=local;territory=zone;waitUntil=now+550;
        }
        if(now<waitUntil)return;
        var manager=GameObjectManager.Instance();
        if(manager==null){Suspend("等待对象列表",data);return;}
        var table=manager->Objects.IndexSorted;
        var o=(GameObject*)local;
        if(o->ObjectIndex>=table.Length||table[o->ObjectIndex].Value!=o)
        {Suspend("等待角色",data);return;}
        thread=Environment.CurrentManagedThreadId;dt=delta;tick++;options=config;
        points.Clear();expired.Clear();
        Select(o);
        if(options.Others)
        {
            nearest.Clear();
            for(int i=0;i<table.Length;i++)
            {
                var obj=table[i].Value;
                if(obj==null||obj==o||!Kind(obj)||obj->DrawObject==null||!obj->DrawObject->IsVisible)continue;
                float dist=Vector3.DistanceSquared(obj->Position,o->Position);
                if(dist<400)nearest.Add((i,dist));
            }
            nearest.Sort(static(a,b)=>a.Distance.CompareTo(b.Distance));
            for(int k=0;k<nearest.Count&&k<10;k++)Select(table[nearest[k].Index].Value);
        }
        foreach(var entry in actors)if(entry.Value.Tick!=tick)expired.Add(entry.Key);
        foreach(var key in expired)actors.Remove(key);
        world.Frame(config.Models&&config.Ik&&points.Count>0,true,territory,points,data);
        issued=Stopwatch.GetTimestamp();Pending=points.Count>0;
        if(!Pending)Status="等待可贴地的姿势";
    }
    private static bool Kind(GameObject* o)=>o->ObjectKind is GameKind.Pc or GameKind.BattleNpc or GameKind.EventNpc or GameKind.Companion or GameKind.Retainer;
    private bool Eligible(GameObject* o,out bool standing)
    {
        standing=false;
        if(o==null||!Kind(o)||o->DrawObject==null||!o->DrawObject->IsVisible||
            o->DrawObject->Object.GetObjectType()!=SceneType.CharacterBase)return false;
        var model=(CharacterBase*)o->DrawObject;
        if(model->GetModelType()!=CharacterBase.ModelType.Human||model->Skeleton==null||
            !Midlander.Supports((int)((Human*)model)->RaceSexId))return false;
        var c=(Character*)o;
        standing=c->Mode is CharacterModes.EmoteLoop or CharacterModes.InPositionLoop or CharacterModes.Performance;
        return (c->Mode is CharacterModes.Normal or CharacterModes.Carrying || (standing&&options.Standing)) &&
            !c->IsWeaponDrawn && !c->IsJumping() && !c->MoveController.IsSwimming &&
            c->MoveController.MovementState==MovementStateOptions.Normal;
    }
    private void Select(GameObject* o)
    {
        if(!Eligible(o,out _))return;
        Vector3 pos=o->Position;
        if(!float.IsFinite(pos.LengthSquared()))return;
        nint key=(nint)o;
        var model=(CharacterBase*)o->DrawObject;
        if(!actors.TryGetValue(key,out var a)||a.Index!=o->ObjectIndex||a.Entity!=o->EntityId||
            a.Draw!=(nint)model||a.Skeleton!=(nint)model->Skeleton)
        {
            actors[key]=a=new(this){Index=o->ObjectIndex,Entity=o->EntityId,Draw=(nint)model,Skeleton=(nint)model->Skeleton};
        }
        a.Tick=tick;points.Add(pos);
    }
    internal bool Begin()
    {
        if(!Pending)return false;
        Pending=false;
        Adjusted=Rays=UsedModels=0;Shift=Lift=0;
        if(Stopwatch.GetElapsedTime(issued).TotalMilliseconds>100)return false;
        if(thread!=Environment.CurrentManagedThreadId){Status="动画线程不匹配，贴地暂停";return false;}
        if(lastStatus!=null)
        {
            lastStatus=null;
            log.Information($"Kinesis terrain ready. IK={options.Ik}, walk={options.Walk}, stairs={options.Stairs}, settle={options.Settle:F2}, maxStep={options.MaxStep:F2}, skirt={options.Skirt:F2}, roll={options.Roll:F2}, others={options.Others}, models={options.Models}.");
        }
        Status="贴地就绪";
        return true;
    }
    internal Dictionary<nint,Actor> Tracks=>actors;
    internal bool Current(GameObject* ptr,Actor a,out bool stand)
    {
        stand=false;
        return ptr!=null&&ptr->EntityId==a.Entity&&ptr->ObjectIndex==a.Index&&
            (nint)ptr->DrawObject==a.Draw&&Eligible(ptr,out stand)&&
            (nint)((CharacterBase*)ptr->DrawObject)->Skeleton==a.Skeleton;
    }
    private static BonePose Read(Transform x)=>new(new(x.Rotation.X,x.Rotation.Y,x.Rotation.Z,x.Rotation.W),
        new(x.Translation.X,x.Translation.Y,x.Translation.Z));
    private static Vector3 Scale(Transform x)=>new(x.Scale.X,x.Scale.Y,x.Scale.Z);
    private static TerrainRig? Build(hkaSkeleton* sk,int n)
    {
        if(sk->ReferencePose.Data==null||sk->ReferencePose.Length<n)return null;
        var names=new string?[n];var parents=new int[n];
        for(int i=0;i<n;i++){names[i]=LocalAnimation.BoneName(sk->Bones.Data+i);parents[i]=sk->ParentIndices.Data[i];}
        var rig=TerrainRig.Bind(names,parents);
        if(rig==null)return null;
        foreach(int j in rig.Path)
        {
            var x=sk->ReferencePose.Data[j];
            rig.Local[j]=Read(x);rig.Scale[j]=Scale(x);
        }
        return rig.Reference()?rig:null;
    }
    internal void Merge(GameObject* obj,hkaPose* pose,Transform* local,int n,PoseEdits edits,float padHeight,TerrainGait gait=default)
    {
        if(!actors.TryGetValue((nint)obj,out var a)||!Current(obj,a,out bool stand)||a.Last==tick)return;
        var sk=pose->Skeleton;
        if(a.Pose!=(nint)pose||a.Definition!=(nint)sk||a.Bones!=(nint)sk->Bones.Data||a.Rig!=null&&a.Rig.Parents.Length!=n)
        {
            a.Reset();a.Pose=(nint)pose;a.Definition=(nint)sk;a.Bones=(nint)sk->Bones.Data;
            a.Rig=Build(sk,n);
            if((nint)obj==player)log.Information($"Kinesis terrain rig={(a.Rig==null?"unsupported":"ready")}, count={n}, path={a.Rig?.Path.Length??0}.");
        }
        var rig=a.Rig;
        if(rig==null){if((nint)obj==player)Status="当前骨架不支持贴地";return;}
        if(a.Last!=tick-1)a.Reset();
        a.Last=tick;
        foreach(int j in rig.Path)
        {
            var x=local[j];
            rig.Local[j]=edits.Dirty[j]?edits.Values[j]:rig.Original(j,Read(x));
            rig.Scale[j]=Scale(x);
        }
        var t=((CharacterBase*)obj->DrawObject)->Skeleton->Transform;
        TerrainTransform root=new(t.Position,t.Rotation,t.Scale);
        if(!a.Fit.Apply(rig,root,obj->Position,obj->DrawOffset.Y,dt,options,a,result,stand,padHeight,gait))return;
        rig.Remember(result);
        Samples++;
        if((nint)obj==player)
        {
            Shift=a.Fit.Shift;Lift=a.Fit.Lift;
            if(a.Fit.FlightWeight>.5f)FlightSamples++;
            var feet=a.Fit.Stance;
            Plants=feet[0].Plants+feet[1].Plants;Predictions=feet[0].Predictions+feet[1].Predictions;
        }
        if(result.Count>0)
        {
            Adjusted++;Changes++;
            for(int i=0;i<result.Count;i++)
            {
                int k=result.Keys[i];
                edits.Put(k,result.Values[k],result.Translate[k]);
            }
        }
        if((nint)obj==player && (Samples==1||Environment.TickCount64>=nextLog))
        {
            nextLog=Environment.TickCount64+(Samples==1?10000:20000);
            log.Information($"Kinesis terrain samples={Samples}, adjusted={Changes}, tracked={Count}, rays={Rays}, pieces={Pieces}, height={Shift:F3}, foot={Lift:F3}, stairFrames={FlightSamples}, grade={a.Fit.Grade:F2}, plants={Plants}, forecasts={Predictions}.");
        }
    }
    internal void Stop(){Reset();world.Stop();}
}
