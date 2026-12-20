// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using static Kinesis.MotionMath;
namespace Kinesis;

// The gait solver has already projected the Peet sole horizontally.
// Preserve that pose and remove just the small residual at a tread edge.
// Always lift a swinging foot independently of the opposite support.
internal sealed class StairFoot
{
    private Vector2 anchor,planar;
    private float lastBody;
    private float level,age,liftTime,shift,rate,baseHeight,anticipated;
    private bool ready,pinned,retired,landed,forecast;
    internal int Plants {get;private set;}
    internal int Predictions {get;private set;}
    internal float Weight {get;private set;}
    internal bool Pinned=>pinned;
    internal float Level=>level;
    internal void Reset()
    {
        ready=pinned=retired=landed=forecast=false;
        age=liftTime=shift=rate=Weight=0;
        planar=default;
    }
    internal Vector3 Solve(int f,Vector3 p,Vector3 ankle,Vector3 toe,Vector3 hip,float scale,
        in FootPlan.Foot sample,StepState path,float body,float dt,in TerrainGait gait,ITerrainProbe probe)
    {
        float pad=f==0?gait.Left:gait.Right;
        bool enabled=gait.Stride && path.Weight>.001f && float.IsFinite(pad) &&
            gait.Rate is >.15f and <6f && sample.Valid && float.IsFinite(sample.GHeel);
        if(!enabled)
        {
            Weight=Math.Max(0,Weight-dt/.09f);
            pinned=forecast=false;
            if(Weight<=0){Reset();return default;}
            return new(planar.X,shift,planar.Y);
        }
        Weight+=Math.Clamp(path.Weight-Weight,-dt/.10f,dt/.075f);
        var centre=Horizontal(Vector3.Lerp(ankle,toe,.47f));
        var root=Horizontal(p);
        var direction=path.Direction;
        float tread=sample.GHeel;
        if(float.IsFinite(sample.GToe) && Math.Abs(sample.GToe-sample.GHeel)<.24f)
        {
            // Prefer the higher surface if the paw straddles the riser.
            tread=Math.Max(sample.GHeel,sample.GToe);
        }
        float rise=ready?p.Y+body-lastBody:0;
        lastBody=p.Y+body;
        float reach=sample.LegLen*.997f;
        float room=MathF.Sqrt(Math.Max(0,reach*reach-Horizontal(hip-ankle).LengthSquared()));
        float low=Math.Max(-.21f*scale,Math.Min(0,hip.Y-ankle.Y-room));
        float needed=tread-lastBody;
        if(!ready)
        {
            level=baseHeight=tread;
            shift=rate=0;ready=true;
        }
        float period=1/gait.Rate;
        if(pad>.046f)
        {
            pinned=retired=false;
            if(landed){baseHeight=level;landed=false;liftTime=0;forecast=false;}
        }
        float gap=Vector2.Distance(anchor,centre);
        if(pinned && (level-lastBody<low-.045f*scale || level-lastBody>.245f*scale || gap>.16f*scale || age>.62f*period || Math.Abs(level-p.Y)>.42f*scale))
        {pinned=false;retired=true;}
        if(!pinned && !retired && pad<.021f && needed>=low-.042f*scale && needed<.275f*scale && Math.Abs(tread-p.Y)<.42f*scale)
        {
            anchor=centre;level=tread;pinned=landed=true;age=0;gap=0;Plants++;
        }
        age+=dt;
        float target=tread,clear=0;
        Vector2 aim=default;
        if(pinned)
        {
            target=level;
            float trust=1-Ease((gap/scale-.066f)/.094f);
            aim=Limit(anchor-centre,.042f*scale)*trust;
        }
        else if(pad>.012f)
        {
            liftTime+=dt;
            float phase=Frac((f==0?0:.5f)-gait.Phase);
            float seconds=Math.Clamp(phase*period-.10f*period,.035f,.27f);
            float progress=Unit(liftTime/(period*.48f));
            float speed=gait.Near.Length()/.12f;
            float lateral=Vector2.Dot(centre-root,new Vector2(direction.Y,-direction.X));
            float advance=Math.Clamp((seconds+.075f)*speed,.13f*scale,.56f*scale);
            var future=direction*advance+new Vector2(direction.Y,-direction.X)*Math.Clamp(lateral,-.2f,.2f);
            var next=probe.Sample(13+f,p+XZ(future),p.Y,.008f).Height;
            if(float.IsFinite(next) && Math.Abs(next-p.Y)<.4f*scale)
            {
                if(!forecast){anticipated=next;forecast=true;}
                else anticipated+=(next-anticipated)*Damp(dt,.055f);
                Predictions++;
            }
            if(forecast)
            {
                float start=Math.Clamp(baseHeight,p.Y-.31f*scale,p.Y+.31f*scale);
                float t=Ease(anticipated>=start?progress*1.55f:(progress-.19f)*1.18f);
                float planned=start+(anticipated-start)*t;
                float follow=Ease((pad-.012f)/.038f)*(1-Ease((progress-.63f)/.37f));
                target=tread+(Math.Max(planned,tread)-tread)*follow;
                clear=Math.Min(.038f*scale,Math.Abs(anticipated-start)*.22f)*follow;
            }
        }
        // Bound axial reach before converting a forecast to a joint target.
        float wanted=target-p.Y-body+clear-(pinned?Math.Max(0,pad)*scale:0);
        if(!pinned)
        {
            // Keep most of the original flight arc. On descent the
            // previously planted step can already be far over the hip.
            // Fade away from it early and reach for the next step.
            float swing=Ease((pad-.012f)/.075f);
            float lead=Vector2.Dot(centre-root,direction);
            float expected=Math.Clamp(path.Slope*lead,-.145f*scale,.155f*scale);
            float trajectory=expected*.70f+clear;
            wanted+=(trajectory-wanted)*swing;
            if(path.Slope<0 && lead>.02f && shift>0)
                wanted=Math.Min(wanted,trajectory);
        }
        wanted=Math.Clamp(wanted,low,.28f*scale);
        float previous=shift;
        // Keep a planted target fixed in world space. Feeding the
        // visual climb through a local spring would make it trail on
        // every ascent, especially when a stride spans several stairs.
        float hold=pinned?1:1-Ease((pad-.005f)/.039f);
        shift-=rise*hold;
        LegIk.Spring(ref shift,ref rate,wanted,4.74f/(pinned?.048f:.094f),dt);
        float change=3.2f*scale*dt+Math.Abs(rise)*hold;
        shift=Math.Clamp(shift,previous-change,previous+change);
        shift=Math.Clamp(shift,low,.28f*scale);
        // Tuck the forward foot slightly on a descent when it otherwise
        // reaches a step below the leg's extension limit.
        float shortfall=Math.Clamp(low-needed,0,.12f*scale);
        if(!pinned && shortfall>0 && path.Slope<-.06f)
        {
            float forward=Vector2.Dot(centre-root,direction);
            aim-=direction*(shortfall*Ease(forward/.29f));
        }
        planar+=(aim-planar)*Damp(dt,.034f);
        return new(planar.X,shift,planar.Y);
    }
}
