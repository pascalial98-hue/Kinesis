// SPDX-License-Identifier: AGPL-3.0-or-later
// 2026-12-19. Replaces the Living World single-frame stair classifier.
// The animation host owns the actual character height. X is a pose offset.
using System.Numerics;
using static Kinesis.MotionMath;
namespace Kinesis;

internal readonly record struct TerrainGait(Vector2 Near,float Left,float Right,float Rate,float Phase,bool Stride)
{
    internal static TerrainGait From(in AnimationFrame a,in PlantHint support)
    {
        bool locomotion=a.State.Node is Node.Stride or Node.Start or Node.Dash or Node.Downshift;
        return new(a.Plan.Near,support.Pose.LeftHeight,support.Pose.RightHeight,a.Tree.Basis.Rate,Frac(a.Tree.Basis.Phase-StrideClock.Centre(a.State.Gait)),
            locomotion && support.Pose.Usable);
    }
}

// Eight samples placed symmetrically around the path, without the centre
// ray. Reusing the actor's stepped Y as a centre sample reintroduces jitter.
internal sealed class StepState
{
    private Vector3 last,at,fitAt;
    private Vector2 axis,scanAxis;
    private float external,velocity,age,scanAge,still,travel,interval,meanSpacing;
    private float edgeY,edgeX,edgeRise,lastCentre,lastEdgeX;
    private float fitY,fitSlope,profileAge,offset;
    private int streak;
    private bool ready,flight,observed,profile,breakSeen,platform;
    internal float Weight {get;private set;}
    internal int Steps {get;private set;}
    internal Vector2 Direction=>axis;
    internal float Slope {get;private set;}
    internal int Scans {get;private set;}
    internal bool Fitted=>profile||flight;
    internal float X=>offset;

    internal void Reset()
    {
        ready=flight=profile=observed=breakSeen=platform=false;
        velocity=Weight=Slope=offset=travel=interval=meanSpacing=still=0;
        axis=scanAxis=default;streak=0;age=profileAge=2;scanAge=1;
    }
    private void Probe(ITerrainProbe probe,Vector3 p,float limit)
    {
        at=p;scanAxis=axis;scanAge=0;Scans++;
        Span<float> levels=stackalloc float[8];
        int n=0,flat=0,risers=0,sign=0;
        float sum=0,cross=0,span=0,prev=0;
        for(int j=0;j<8;j++)
        {
            float x=(j-3.5f)*.16f;
            float y=probe.Sample(5+j,p+XZ(axis*x),p.Y,.008f).Height-p.Y;
            if(!float.IsFinite(y)||Math.Abs(y)>.68f)return;
            if(j>0)
            {
                float dy=y-prev;
                if(Math.Abs(dy)<.022f)flat++;
                else if(Math.Abs(dy)>.047f)
                {
                    if(Math.Abs(dy)>limit || sign!=0 && Math.Sign(dy)!=sign)return;
                    sign=Math.Sign(dy);risers++;
                }
            }
            levels[n++]=prev=y;sum+=y;cross+=y*x;span+=x*x;
        }
        platform=Math.Abs(levels[5])<.022f&&Math.Abs(levels[6])<.022f&&Math.Abs(levels[7])<.022f;
        if(platform)profile=false;
        // A wall, isolated kerb, continuous ramp or a gap is not a flight.
        float slope=cross/span,mean=sum/n;
        if(flat<2||risers<2||Math.Abs(slope) is <.115f or >1.12f||Math.Abs(mean)>.215f)return;
        for(int j=0;j<n;j++)
            if(Math.Abs(levels[j]-mean-slope*((j-3.5f)*.16f))>.205f)return;
        fitAt=p;fitY=p.Y+mean;fitSlope=slope;profileAge=0;profile=true;
    }
    private void Edge(float rise,float startY,float dx)
    {
        // Merge a rise distributed over several frames. Distance between
        // risers, rather than elapsed frames, estimates the fallback grade.
        if(streak==0 || Math.Sign(rise)!=Math.Sign(edgeRise) || (dx>.18f&&profile))
        {
            lastCentre=edgeY+edgeRise*.5f;lastEdgeX=edgeX;
            edgeX=travel-dx*.5f;edgeY=startY;edgeRise=rise;
            interval=edgeX-lastEdgeX;
            flight=observed && age<.78f && interval is >.105f and <1.45f &&
                Math.Sign(rise)==Math.Sign(edgeY-lastCentre);
            // The measured tread length is quantized by a frame of
            // movement. Average successive spacings for the fallback.
            if(!flight)meanSpacing=0;
            else meanSpacing=meanSpacing>0?meanSpacing+.26f*(interval-meanSpacing):interval;
            observed=true;Steps++;streak=1;
        }
        else
        {
            edgeRise+=rise;edgeX+=dx*.5f;interval=edgeX-lastEdgeX;streak++;
        }
        if(streak<=3){age=0;breakSeen=true;}
        else flight=false;
    }
    internal float Update(Vector3 p,float baseY,float dt,TerrainOptions opt,ITerrainProbe probe,in TerrainGait gait)
    {
        Vector3 d=p-last;
        float dy=d.Y,dx=Horizontal(d).Length(),db=baseY-external;
        var before=last;last=p;external=baseY;
        if(!ready||!opt.Stairs||dx>Math.Max(1.25f,dt*14)||Math.Abs(dy)>opt.MaxStep||
            (Math.Abs(dy)>.025f && Math.Abs(db+dy)<.018f))
        {Reset();ready=opt.Stairs;return 0;}
        age+=dt;profileAge+=dt;scanAge+=dt;
        still=dx<.0005f?still+dt:0;
        travel+=dx;
        if(dx>.0005f)
        {
            var dir=Horizontal(d)/dx;
            if(gait.Near.LengthSquared()>.0005f && Vector2.Dot(Vector2.Normalize(gait.Near),dir)>.75f)
                dir=Vector2.Normalize(dir+.35f*Vector2.Normalize(gait.Near));
            if(Vector2.Dot(axis,dir)<.45f)
            {
                observed=flight=profile=platform=false;streak=0;velocity=0;scanAge=1;
            }
            axis=dir;
            if(Vector2.Dot(axis,scanAxis)<.85f)profile=false;
            float threshold=profile||age<.38f?.075f:.18f;
            if(opt.Ik && (scanAge>=.105f||Horizontal(p-at).LengthSquared()>=threshold*threshold||
                Vector2.Dot(axis,scanAxis)<.91f))
            {
                // Cheap look-ahead while on level ground. Detailed probes
                // only when the course ahead changes or we just rose/fell.
                if(!profile && age>.38f && Math.Abs(dy)<.025f)
                {
                    float front=probe.Sample(12,p+XZ(axis*.56f),p.Y,.008f).Height;
                    if(!float.IsFinite(front)||Math.Abs(front-p.Y)<.043f)
                    {at=p;scanAxis=axis;scanAge=0;}
                    else Probe(probe,p,opt.MaxStep);
                }
                else Probe(probe,p,opt.MaxStep);
            }
        }
        float ahead=Vector2.Dot(Horizontal(p-fitAt),scanAxis);
        if(profileAge>.18f||Math.Abs(ahead)>.27f||still>.10f)profile=false;
        // At low frame rates a sprint on a ramp can cover over 10 cm
        // vertically in a single frame. Only treat the excess over its
        // measured gradient as evidence of an abrupt collision step.
        bool followsGrade=profile && Math.Abs(dy-dx*fitSlope)<Math.Max(.024f,dx*.1f);
        // With one or more treads per frame a skipped rise is as
        // informative as a double rise. Keep continuity through both.
        if(profile && !platform && Weight>.7f && dx>.12f && Math.Abs(dy)<.003f && Math.Abs(fitSlope*dx)>.05f)
        {breakSeen=true;age=0;}
        if(Math.Abs(dy)>.025f && (!followsGrade||breakSeen&&age<.55f) && (Math.Abs(dy)>.61f*dx||Math.Abs(dy)>.078f))
            Edge(dy,before.Y,dx);
        else streak=0;

        if(age>.62f||travel-edgeX>interval*1.32f+.055f||still>.12f)flight=false;
        if(age>.55f)breakSeen=false;
        float target=0,grade=0;
        if(platform&&scanAge<.14f&&Math.Abs(p.Y-at.Y)<.02f)
        {target=grade=0;}
        else if(profile)
        {
            target=fitY+ahead*fitSlope-p.Y;
            grade=fitSlope;
        }
        else if(flight)
        {
            float spacing=streak>1?interval:meanSpacing;
            grade=Math.Clamp((edgeY+edgeRise*.5f-lastCentre)/spacing,-1.1f,1.1f);
            // Without forward geometry stay a fraction of a rise behind
            // the centre line, reserving room to brake at a landing.
            float reserve=edgeRise<0 && opt.Ik && opt.Walk?.22f:.39f;
            target=edgeY+edgeRise*reserve+grade*(travel-edgeX)-p.Y;
            float exit=Ease(((travel-edgeX)/spacing-.95f)/.39f);
            target*=1-exit;grade*=1-exit;
        }
        // No vertical correction for a smooth collision ramp under visible
        // treads. The foot layer can still use their individual heights.
        float use=Fitted&&still<.085f?1:0;
        Weight+=Math.Clamp(use-Weight,-dt/.17f,dt/.105f);
        Slope+=((use>0?grade:0)-Slope)*Damp(dt,.064f);
        if(!breakSeen||streak>3 && !profile)
        {
            if(Math.Abs(offset)<.0002f){offset=velocity=0;return 0;}
            target=grade=0;dy=0;
        }
        if(still>.045f){target=grade=0;}
        float bound=Math.Min(.32f,opt.MaxStep);
        target=Math.Clamp(target,-bound,bound);
        // Integrate in a moving reference frame. Subtract exactly the
        // vertical jump, advance by the fitted slope, then spring only the
        // residual. No fixed per-frame mm threshold or physical Y writes.
        float rate=grade*dx/dt;
        if(grade==0 && target==0 && (offset-dy)*velocity<0)
        {
            // Brake before the landing, without a bounce back to the floor.
            float top=Math.Abs(offset-dy)*4.74f/opt.Settle;
            velocity=Math.Clamp(velocity,-top,top);
        }
        offset+=rate*dt-dy;velocity-=rate;
        // If the profile disappeared, unwind any remaining lead gently
        // once we have travelled beyond the predicted next edge.
        bool unwind=!profile&&!platform&&observed&&offset*edgeRise>0&&
            travel-edgeX>meanSpacing&&Math.Abs(grade)<.025f;
        float settle=unwind?Math.Max(.43f,opt.Settle):opt.Settle;
        LegIk.Spring(ref offset,ref velocity,target,4.74f/settle,dt);
        velocity+=rate;
        offset=Math.Clamp(offset,-opt.MaxStep,opt.MaxStep);
        if(Math.Abs(offset)<.0001f&&Math.Abs(velocity)<.002f&&grade==0)offset=velocity=0;
        return offset;
    }
}
