cbuffer Frame : register(b0)
{
    row_major float4x4 Model;
    row_major float4x4 VP;
    float4 Dye;
    float4 CameraAndSprite;
    float4 Params; // inverse target size, use scene depth, reversed Z
    float4 Flow; // layer, phase, flight time, wind instancing
    float4 DepthGrid; // active extent in texels, perspective depth coefficient, reserved
};
struct Parcel { float4 centre,across,up,tint; };
cbuffer Wind : register(b1) { Parcel air[64]; };
Texture2D<float4> Albedo : register(t0);
Texture2D<float> Scene : register(t1);
Texture2D<float4> Bump : register(t2);
Texture2D<float4> Finish : register(t3);
Texture2D<float4> Emission : register(t4);
SamplerState LinearClamp : register(s0);

struct VIn { float3 p: POSITION; float3 n: NORMAL; float2 uv: TEXCOORD; float4 tangent: TANGENT; };
struct Payload
{
    float4 clip : SV_POSITION;
    centroid float3 world : TEXCOORD0;
    float3 normal : TEXCOORD1;
    float2 uv : TEXCOORD2;
    float4 tangent : TEXCOORD3;
    nointerpolation float4 color : TEXCOORD4;
    nointerpolation float2 effect : TEXCOORD5;
};
Payload VS(VIn v, uint instance : SV_InstanceID)
{
    Payload o;
    float core=0,veilWidth=0;
    float4 world=mul(float4(v.p,1),Model);
    [branch] if(Flow.w<-.5)
    {
        // Four influences, with index and half-weight packed into one
        // float each. Slots refer only to our private 64-entry palette.
        float4 position=float4(v.p,1);
        float3 q=0, normal=0;
        [unroll] for(int j=0;j<4;j++)
        {
            float k=v.tangent[j],w=frac(k)*2;
            Parcel a=air[min(63,(uint)k)];
            if(k<1)core+=w;
            q+=w*float3(dot(a.centre,position),dot(a.across,position),dot(a.up,position));
            normal+=w*float3(dot(a.centre.xyz,v.n),dot(a.across.xyz,v.n),dot(a.up.xyz,v.n));
        }
        world=mul(float4(q,1),Model);
        v.n=normal;
    }
    o.color=Dye;
    o.effect=Flow.xy;
    [branch] if(Flow.w>.5)
    {
        Parcel a=air[instance];
        world=float4(a.centre.xyz+a.across.xyz*v.p.x+a.up.xyz*v.p.y,1);
        o.color=a.tint;
        o.effect=float2(a.across.w,a.centre.w);
        if(a.across.w>20.5)v.tangent.w=length(a.across.xyz)/max(length(a.up.xyz),.00001);
        if(a.across.w>21.5 && a.across.w<22.5)veilWidth=length(a.up.xyz);
    }
    float4 q=mul(world,VP);
    if(Params.w>0)q.z=q.w-q.z;
    o.clip=q;o.world=world.xyz;
    o.normal=mul(v.n,(float3x3)Model);
    o.tangent=float4(mul(v.tangent.xyz,(float3x3)Model),v.tangent.w);
    if(Flow.w<-.5)o.tangent.w=core;
    if(veilWidth>0)o.tangent.x=veilWidth;
    o.uv=v.uv;
    return o;
}

// Work in associated color until all overlapping particles and the solid
// staff have been resolved. The host UI expects straight alpha.
Texture2DMS<float4,4> Surface : register(t5);
float4 straight(float4 c)
{
    return float4(c.rgb/max(c.a,1.0/1024),c.a);
}
float4 coverage(int2 p)
{
    return .25*(Surface.Load(p,0)+Surface.Load(p,1)+Surface.Load(p,2)+Surface.Load(p,3));
}
// A small intra-frame filter. Empty pixels remain empty, so a nearby
// highlight cannot bleed across the rider or leave a stale silhouette.
// Sub-half-code coverage from MSAA must stay invisible on the RGBA8 target.
float3 shutter(float2 xy)
{
    float u=saturate(dot(xy-CameraAndSprite.xy,CameraAndSprite.zw));
    float2 d=lerp(Dye.xy,Dye.zw,u);
    return float3(d,saturate(length(d)*.85));
}
float4 finishExposure(float4 c,float4 a,float4 b,float weight)
{
    // Bound the influence of opaque neighbours on the thin, translucent
    // rim of the glints. Blend in premultiplied space before resolving UI.
    float4 t=lerp(c,(a+b)*.5,.46*weight);
    t*=min(1,(c.a*1.22)/max(1.0/4096,t.a));
    return straight(t);
}
float4 Resolve(Payload i): SV_Target
{
    int2 p=int2(i.clip.xy);
    float4 c=coverage(p);
    [branch] if(Params.z<.5 || c.a<=.5/255)return straight(c);
    float3 d=shutter(i.clip.xy);
    int2 left=int2(clamp(i.clip.xy-d.xy,0,Params.xy));
    int2 right=int2(clamp(i.clip.xy+d.xy,0,Params.xy));
    return finishExposure(c,coverage(left),coverage(right),d.z);
}
float4 Single(Payload i): SV_Target
{
    float4 c=Albedo.Load(int3(i.clip.xy,0));
    [branch] if(Params.z<.5 || c.a<=.5/255)return straight(c);
    float3 d=shutter(i.clip.xy);
    int2 left=int2(clamp(i.clip.xy-d.xy,0,Params.xy));
    int2 right=int2(clamp(i.clip.xy+d.xy,0,Params.xy));
    return finishExposure(c,Albedo.Load(int3(left,0)),Albedo.Load(int3(right,0)),d.z);
}
float4 luminous(float3 tint,float opacity)
{
    float a=saturate(opacity);
    clip(a-.0025);
    return float4(saturate(tint)*a,a);
}
float4 flowEffect(Payload i)
{
    float2 uv=i.uv,p=2*uv-1;
    float kind=i.effect.x,phase=i.effect.y;
    float r=dot(p,p);
    float3 color=i.color.rgb;
    float opacity=i.color.a;
    if(kind<2.5)
    {
        float g=exp2(-6.3*r)+.42*exp2(-48*r);
        return luminous(lerp(color,1,.36*exp2(-11*r)),opacity*g*saturate((1-r)*3));
    }
    if(kind<3.5)
    {
        // Tiny drifting beads. Keep the soft rim at a distance.
        float q=dot(p*float2(.84,1),p*float2(.84,1));
        float soft=exp2(-5.1*q),bright=exp2(-21*q);
        return luminous(lerp(color,1,bright*.69),opacity*(soft*.72+bright*.65)*saturate((1-r)*4));
    }
    if(kind<4.5)
    {
        // Short air strokes with two feathered tips. No line spans the wake.
        float envelope=saturate(1-p.x*p.x);
        float y=p.y-phase*.48*(.33-p.x*p.x);
        float w=.045+.205*envelope;
        float core=exp2(-2.5*y*y/(w*w+min(.21,.39*fwidth(y)*fwidth(y))));
        float haze=exp2(-7.8*y*y);
        return luminous(lerp(color,1,.39*core),opacity*envelope*envelope*
            (.86*core+.33*haze)*saturate(4-4*abs(p.y)));
    }
    if(kind<5.5)
    {
        float2 d=abs(p);
        float energy=exp2(-18*r)+.82*exp2(-83*d.x*d.y-2.7*r);
        return luminous(lerp(color,1,exp2(-9*r)),opacity*energy*saturate(1-r));
    }
    float a=floor(phase*4);
    float2 c0=uv*.5+.5*float2(fmod(a,2),fmod(floor(a*.5),2));
    float2 c1=uv*.5+.5*float2(fmod(a+1,2),fmod(floor((a+1)*.5),2));
    float fog=lerp(Albedo.SampleLevel(LinearClamp,c0,0).r,Albedo.SampleLevel(LinearClamp,c1,0).r,frac(phase*4));
    return luminous(color,opacity*(.50+1.18*fog)*exp2(-4.8*r)*saturate(1-r));
}
float3 directLight(float3 N,float3 V,float3 L,float3 paint,float3 specTint,float rough)
{
    float3 H=normalize(V+L);
    float nl=saturate(dot(N,L)),nv=max(.075,saturate(dot(N,V)));
    float nh=saturate(dot(N,H)),vh=saturate(dot(V,H));
    float a=rough*rough,aa=a*a;
    float d=nh*nh*(aa-1)+1;
    float dist=aa/(3.14159*d*d+.00004);
    float k=(rough+1)*(rough+1)*.125;
    float vis=.25/((nl*(1-k)+k)*(nv*(1-k)+k));
    float3 fres=lerp(specTint,1,pow(1-vh,5));
    return (paint*.3183+dist*vis*fres)*nl;
}
float4 lacquer(Payload i,float3 base)
{
    float3 n=normalize(i.normal);
    float3 tangent=normalize(i.tangent.xyz-dot(n,i.tangent.xyz)*n);
    float3 bitangent=cross(n,tangent)*sign(i.tangent.w);
    float2 xy=Bump.Sample(LinearClamp,i.uv).rg*2-1;
    float3 N=normalize(xy.x*tangent+xy.y*bitangent+sqrt(saturate(1-dot(xy,xy)))*n);
    float4 finish=Finish.Sample(LinearClamp,i.uv);
    float3 glow=Emission.Sample(LinearClamp,i.uv).rgb;
    float3 V=normalize(CameraAndSprite.xyz-i.world);
    if(dot(N,V)<0)N=-N;
    float metal=saturate(finish.r*.96);
    float rough=clamp(1.03-finish.a*1.10,.22,.76);
    float cavity=lerp(.56,1,finish.g);
    float3 specTint=lerp(.042,base,metal);
    float3 pigment=base*(1-.83*metal);
    float3 R=reflect(-V,N);
    // A sky and two broad reflected cards give the faceted metal readable
    // highlights. No game light probes or world color targets are bound.
    float3 env=lerp(float3(.12,.083,.065),float3(.78,.91,1.12),smoothstep(-.34,.45,R.y));
    float deck=1-smoothstep(.07,.12+.44*rough,abs(dot(R,normalize(float3(.20,.87,-.38)))-.52));
    env+=float3(1.23,1.06,.83)*deck*(1-.58*rough);
    float fres=pow(1-saturate(dot(N,V)),4);
    float3 lit=(pigment*(.32+.11*N.y)+env*lerp(specTint,1, .37*fres)*(1-.50*rough))*cavity;
    lit+=float3(2.36,2.08,1.82)*directLight(N,V,normalize(float3(.51,1,.36)),pigment,specTint,rough);
    lit+=float3(.62,.92,1.28)*directLight(N,V,normalize(float3(-.35,.46,-1)),pigment,specTint,rough);
    lit+=float3(.93,.125,.14)*metal*saturate(.5-R.y)*.045;
    lit+=glow*float3(3.9,.47,.62)*(.96+.04*sin(Flow.z*5.7));
    float3 color=pow(saturate(lit*(1+lit*.15)/(1+.78*lit)),1/2.2);
    return float4(color*Dye.a,Dye.a);
}

// All electric billboards share an R8 sheet. UVs address texel centres
// inside each source tile, including the four-frame fork and smoke pages.
float stormMask(float2 uv,float2 origin,float2 extent)
{
    float2 dx=ddx(uv)*extent,dy=ddy(uv)*extent;
    float level=clamp(.5*log2(max(1,max(dot(dx,dx),dot(dy,dy))))-.42,0,5);
    float2 inset=min(extent*.25,.5*exp2(ceil(level)));
    float2 px=origin+clamp(uv*extent,inset,extent-inset);
    return Albedo.SampleLevel(LinearClamp,px/float2(2048,2560),level).r;
}
float plasma(float2 p)
{
    return stormMask(p,float2(1536,2048),512);
}
float4 stormSprite(Payload i)
{
    float2 uv=i.uv,p=2*uv-1;
    float kind=i.effect.x,phase=i.effect.y;
    float3 pigment=i.color.rgb;
    float alpha=i.color.a;
    float4 result=0;
    [branch] if(kind>24.5)
    {
        // Hot, chipped specks with an off-centre core and a diffuse halo.
        float2 a=p+float2(.12*(phase-.5),0);
        float d=dot(p,p);
        float kernel=abs(a.x)*(.78+.28*phase)+abs(a.y+.14*p.x);
        float hot=exp2(-12.5*lerp(dot(a,a),kernel*kernel,phase*.69));
        float halo=exp2(-6.2*d);
        float3 lit=lerp(pigment,1,hot*.78);
        result=luminous(lit,alpha*(hot*1.37+.51*halo)*saturate(3.4*(1-d)));
    }
    else if(kind>23.5)
    {
        // Ragged displaced volume at the instant the actor breaks apart.
        float n=plasma(uv*.70+.15+.125*float2(sin(phase*13),cos(phase*9)));
        float m=stormMask(float2(uv.x,uv.y+.18*(n-.29)),float2(1408,2176),128);
        float envelope=saturate((1-dot(p,p))*3.2);
        float filament=saturate(n*4)*(.21+.79*m);
        float3 tint=lerp(pigment,1,saturate(1.12*n+.71*m));
        result=luminous(tint,alpha*(filament+.18*m)*envelope);
    }
    else
    {
        float id=round(phase);
        float2 corner=0,extent=float2(2048,1024);
        float contrast=1.71;
        float2 fade=float2(5,5);
        if(id==1){corner=1024;extent=1024;contrast=1.07;}
        if(id==2){corner=float2(0,2048);extent=float2(1024,256);contrast=1.30;}
        if(id==3){corner=float2(1280,2048);extent=float2(256,128);contrast=1.4;}
        if(id>=4 && id<8)
        {
            corner=float2(1024,2048)+float2(fmod(id,2),floor((id-4)*.5))*128;
            extent=128;contrast=1.76;fade=12;
        }
        if(id>=8 && id<12)
        {
            corner=float2(0,1024+(id-8)*256);extent=float2(1024,256);contrast=1.04;
        }
        if(id>=12)
        {
            corner=float2(1280,2176)+float2(fmod(id,2),floor((id-12)*.5))*64;
            extent=64;contrast=.96;fade=10;
        }
        float envelope=saturate((1-abs(p.x))*fade.x)*saturate((1-abs(p.y))*fade.y);
        float m=stormMask(uv,corner,extent);
        [branch] if(id<=3)
        {
            // Prevent a narrow edge from popping in and out at a distance.
            float2 dy=float2(0,min(.032,fwidth(uv.y)*.33));
            float hi=stormMask(uv+dy,corner,extent);
            float lo=stormMask(uv-dy,corner,extent);
            m=.54*m+.23*(hi+lo)+.27*max(hi,lo);
        }
        float intensity=saturate(contrast*m);
        float3 tint=lerp(pigment,1,step(id,11)*intensity*lerp(.59,.17,saturate(pigment.r-pigment.g)));
        result=luminous(tint,alpha*intensity*envelope);
    }
    return result;
}

float4 thunder(Payload i)
{
    float kind=i.effect.x,phase=i.effect.y;
    float2 uv=i.uv,p=2*uv-1;
    float3 color=i.color.rgb;
    float opacity=i.color.a;
    float4 lit=0;
    [branch] if(kind>20.5)
    {
        // Narrow white discharge, saturated blue-green sheath and a soft
        // fringe. Width in pixels is bounded at long viewing distances.
        float end=.84-(1-abs(p.x))*i.tangent.w;
        float cap=max(0,end);
        float d=p.y*p.y+cap*cap;
        float w=max(.152,min(.48,fwidth(p.y)*.62));
        float hot=exp2(-1.58*d/(w*w));
        float glow=exp2(-10*d);
        float rim=exp2(-72*(p.y-.38)*(p.y-.38)-50*cap*cap)*phase*1.26;
        float fade=saturate(4-4*d)*saturate(4*(.84-cap));
        float ruby=saturate((color.r-color.g)*1.3);
        float shortLine=saturate((i.tangent.w-.84)*1.6);
        float3 mint=lerp(float3(.01,.85,.70),float3(.09,1,.70),glow);
        mint=lerp(mint,float3(.95,.04,.17),ruby);
        float3 core=lerp(color,float3(.99,1,1),hot*(.97-.68*ruby));
        color=lerp(mint,core,saturate(.34*glow+1.10*hot));
        color=lerp(color,float3(1,.075,.205),rim*.94);
        float scatter=(.43+.57*shortLine)*(.64*glow+.32*exp2(-3.3*d));
        lit=luminous(color,opacity*fade*(1.13*hot+scatter+rim));
    }
    else if(kind>19.5)
    {
        float r=dot(p,p);
        float g=exp2(-5.2*r)+.28*exp2(-15*r);
        lit=luminous(lerp(float3(.02,.67,.81),color,exp2(-1.6*r)),
                     opacity*g*saturate((1-r)*3));
    }
    else if(kind<7.5)
    {
        // Core, green air and a narrow, intermittent crimson fringe.
        // Derivatives keep the split legible on the far side of a turn.
        float width=max(.134,min(.53,fwidth(p.y)*.57));
        float glint=exp2(-1.7*p.y*p.y/(width*width));
        float soft=exp2(-14*p.y*p.y);
        float edge=exp2(-102*(p.y-.31)*(p.y-.31))*phase;
        float fade=saturate((1-abs(p.x))*10)*saturate((1-abs(p.y))*4);
        float energy=.91*glint+.74*soft+.29*exp2(-4*p.y*p.y);
        color=lerp(float3(.035,1,.72),color,saturate(.63*soft+.94*glint));
        color=lerp(color,float3(1,.095,.26),edge*.9);
        lit=luminous(color,fade*opacity*(energy+.89*edge));
    }
    else if(kind<8.5)
    {
        // The electrical sprite has white RGB outside its alpha, and
        // a warm secondary streak stored below its green centreline.
        float4 v=Albedo.SampleLevel(LinearClamp,uv,0);
        float peak=max(v.r,max(v.g,v.b));
        float3 bolt=lerp(float3(.03,.93,.65),float3(1,.1,.21),saturate(3*(v.r-v.g)));
        lit=luminous(lerp(bolt,color,saturate(peak*1.46)*(1-.92*saturate((v.r-v.g)*3))),opacity*v.a*(.55+.60*peak)*
                     saturate((1-abs(p.x))*6)*saturate((1-abs(p.y))*5));
    }
    else if(kind<11.5 || (kind>=14.5 && kind<16.5))
    {
        // Rotate the light-field in its own plane. No view-space tracking.
        if(kind<9.5)
        {
            float s,c;sincos(phase,s,c);
            p=float2(c*p.x-s*p.y,s*p.x+c*p.y);uv=.5+.5*p;
        }
        float ink=Albedo.SampleLevel(LinearClamp,uv,0).r;
        if(kind>=9.5 && kind<10.5)
        {
            // UV.y is zero at the skyline and one at the light source.
            float w=.095+.895*(1-uv.y);
            float spread=saturate((1-abs(p.x)/w)*7);
            float beam=.78+.22*sin(phase+p.x/w*23);
            ink=(.32+.71*ink)*spread*beam*saturate(13*uv.y)*saturate(10*(1-uv.y));
            lit=luminous(lerp(color,1,.24*ink),opacity*ink);
        }
        else lit=luminous(lerp(color,1,ink*.48),opacity*ink*saturate(9-9*dot(p,p)));
    }
    else if(kind>=17.5)
    {
        // Anti-aliased points, roof lines and a pale scan grid. At distance,
        // reduce to the average density instead of flickering sub-pixel dots.
        float2 d=max(fwidth(uv),.0001);
        float2 grid=float2(11,15);
        float2 delta=abs(frac(uv*grid)-.5);
        float2 fw=min(1,d*grid);
        float2 lineCoverage=1-smoothstep(.075-fw*.5,.093+fw*.5,delta);
        lineCoverage=lerp(lineCoverage,.17,smoothstep(.32,.97,fw));
        float dotCoverage=lineCoverage.x*lineCoverage.y;
        float2 rim=1-smoothstep(.007,.009+d*1.3,.5-.5*abs(p));
        float edge=max(rim.x,rim.y);
        if(kind<18.5)
        {
            float profile=.88+.12*sin(phase*4.1+uv.x*13);
            float strength=(.061+.21*uv.y+.11*lineCoverage.x+.091*lineCoverage.y+
                       .77*dotCoverage+.12*edge)*profile;
            float3 surface=lerp(color,float3(.62,1,.68),.54*uv.y);
            lit=luminous(lerp(surface,1,.61*dotCoverage+.29*edge),opacity*strength);
        }
        else
        {
            float strength=.039+.12*lineCoverage.y+.14*dotCoverage+.64*edge;
            lit=luminous(lerp(color,1,.41*edge),opacity*strength);
        }
    }
    else if(kind>=16.5)
    {
        float4 a=Albedo.SampleLevel(LinearClamp,uv,0);
        float v=max(a.r,max(a.g,a.b));
        lit=luminous(lerp(color,1,v*.64),opacity*v*a.a);
    }
    else
    {
        float4 a=Albedo.SampleLevel(LinearClamp,uv,0);
        float3 n=normalize(i.normal+1e-8),eye=normalize(CameraAndSprite.xyz-i.world);
        float rim=pow(1-saturate(abs(dot(n,eye))),3);
        float3 sun=normalize(float3(.45,.92,.38));
        float diffuse=.72+.28*saturate(dot(n,sun))+.095*n.y;
        float spec=pow(saturate(dot(n,normalize(eye+sun))),25);
        if(kind<12.5)
        {
            float gleam=.45+.40*sin(uv.x*26+phase*.035);
            float3 thread=lerp(a.rgb,float3(.8,1,.89),.46+.23*gleam);
            float feather=saturate(min(uv.y,1-uv.y)*19);
            float ink=saturate(1.64*(a.r-.27)+.14*gleam);
            thread=lerp(thread,float3(1,1,.964),ink*.61);
            lit=luminous(thread+rim*.15,opacity*feather*(.14+.57*a.a+.25*ink));
        }
        else
        {
            float3 paint=a.rgb*diffuse+rim*float3(.14,.16,.16);
            if(kind<13.5)
            {
                // Slot zero is the central lamp. The eight dark plates
                // around it articulate independently of the light source.
                float lamp=saturate(i.tangent.w);
                paint+=.28*spec+float3(.09,.42,.22)*a.a*.45;
                paint=lerp(paint,float3(.42,1,.48)+.46*rim+.29*a.rgb,lamp);
            }
            else paint+=.078*spec+float3(.042,.026,.011);
            lit=luminous(paint,opacity);
        }
    }
    return lit;
}

// Only the depth-matched garment receives the white core. Retain a
// softer afterimage when Alpha stops the actor writing depth. No scene
// colour, additional texture or previous-frame capture is needed.
float4 veilLight(Payload i,float silhouette,float surface)
{
    float2 p=i.uv*2-1;
    float cap=max(0,1-(1-abs(p.x))*i.tangent.w);
    float r=sqrt(p.y*p.y+cap*cap);
    float t=i.effect.y;
    // Move the pattern with each limb. A screen-space scan line turns
    // into horizontal bars when applied across a bright body.
    float noise=plasma(.2+.61*i.uv+.15*float2(sin(t*20),cos(t*13)));
    float lane=.87*p.x+.42*p.y+.32*noise+.12*sin(6*p.y-4*p.x+13*t);
    float drift=sin(7.8*lane+23*t)+.4*sin(16.4*lane-56*t);
    float radius=.53+.05*drift;
    float arc=r-radius;
    float w=max(.037,min(.24,fwidth(r)*.85));
    float strips=smoothstep(.72,1.01,sin(2.65*lane+10*t)*.6+sin(7.3*lane-31*t)*.54);
    float current=.41+.42*sin(5.71*lane+18*t)+.20*sin(37*p.x+8*t);
    float broken=exp2(-2*arc*arc/(w*w))*saturate(current);
    float shell=exp2(-14*arc*arc)*(.25+.08*sin(16*p.x-34*t));
    float fleck=exp2(-3.5*r*r)*strips;
    float shiver=.17+.83*saturate(noise*5.1);
    float glow=1.24*silhouette+(.40*broken+.56*shell)*shiver+.40*fleck+.25*noise;
    float3 ink=lerp(float3(.11,1,.70),float3(.92,1,.98),saturate(silhouette+.71*broken+.65*strips));
    // Phase is signed: charge before vanishing, shed the charge more
    // slowly after reappearing. Only the skin gets this hold, not the air.
    float pulse=t<0?smoothstep(0,.022,-t)*(1-smoothstep(.109,.190,-t))
                   :1-smoothstep(.122,.310,t);
    float flow=saturate(.42+noise*1.6+.11*drift+.10*current);
    float fill=pulse*(1-smoothstep(.56,.96,r))*(.79+.20*flow);
    // The model can be dithered, entirely culled, or waiting for its
    // first bone callback. Keep a tight, softer core in the holes.
    float body=fill*lerp(.78*exp2(-2.85*r*r),1,surface);
    // Let the initial white flash break back into mint currents. Vary
    // colour more than opacity so overlapping limbs stay readable.
    float peak=t<0?smoothstep(.013,.032,-t)*(1-smoothstep(.053,.109,-t))
                  :1-smoothstep(.030,.112,t);
    float vein=saturate(.19*flow+.47*strips+.56*broken+.46*noise);
    float hot=saturate(.53*peak+.54*vein-.13*r-.22*silhouette);
    float3 white=lerp(float3(.07,1,.78),float3(.97,1,.99),hot);
    float emission=i.color.a*glow*saturate((1-r)*4.5);
    return luminous(lerp(ink,white,saturate(1.35*body)),emission+(1-saturate(emission))*body);
}
float4 PS(Payload i): SV_Target
{
    float visibility=1,outline=0,surface=0;
    if(Params.z>0)
    {
        uint w,h;
        Scene.GetDimensions(w,h);
        float2 limit=float2(w,h);
        float2 grid=all(DepthGrid.xy>=1) && all(DepthGrid.xy<=limit)?DepthGrid.xy:limit;
        int2 xy=(int2)clamp(i.clip.xy*Params.xy*grid,0,grid-1);
        float depth=Scene.Load(int3(xy,0));
        if(Params.w>0)depth=1-depth;
        // Recover the physical gap along the view direction. Exclude
        // cleared samples, even at long camera distances.
        float viewZ=dot(float4(i.world,1),float4(VP._14,VP._24,VP._34,VP._44));
        float slope=DepthGrid.z/max(.0001,viewZ*viewZ);
        // On a very narrow triangle the pixel centre may fall outside the
        // primitive. Reproject a covered position instead of extrapolating
        // depth from the uncovered centre of an MSAA pixel.
        float sampleZ=dot(float4(i.world,1),float4(VP._13,VP._23,VP._33,VP._43))/max(viewZ,1e-6);
        if(Params.w>0)sampleZ=1-sampleZ;
        float gap=depth-sampleZ;
        float bias=DepthGrid.z>0?min(.00012,.00000016+.0013*slope):.0000015;
        [branch] if(i.effect.x>21.5 && i.effect.x<22.5 && slope>1e-9 && depth<.9999999)
        {
            // The depth of this quad runs through the bones. Accept only
            // surfaces inside a fitted volume, in physical view-space units.
            float dz=gap/max(.000001,slope*viewZ-gap);
            float offset=dz*viewZ;
            float size=max(.001,i.color.g),width=i.tangent.x;
            float pad=min(.14*size,i.color.b*width);
            float nearLimit=min(.56*size,pad+.205*size+.46*width);
            float farLimit=pad+.33*width;
            clip(offset+nearLimit);
            if(offset<farLimit)
            {
                float worldY=i.world.y+(i.world.y-CameraAndSprite.y)*dz;
                float above=smoothstep(.008,.060,(worldY-i.color.r)/size);
                float reach=smoothstep(-nearLimit,.079*size-nearLimit,offset)*
                            (1-smoothstep(pad+.095*width,farLimit,offset));
                int stride=(int)clamp(round(grid.y*.00155),1,4);
                int2 dx=int2(stride,0),dy=dx.yx;
                int2 top=(int2)grid-1;
                float4 taps=float4(Scene.Load(int3(min(xy+dx,top),0)),Scene.Load(int3(max(xy-dx,0),0)),
                                   Scene.Load(int3(min(xy+dy,top),0)),Scene.Load(int3(max(xy-dy,0),0)));
                if(Params.w>0)taps=1-taps;
                float farthest=max(max(taps.x,taps.y),max(taps.z,taps.w));
                // A wall a short distance ahead of a joint also falls in
                // this interval. Perspective depth is affine on a plane.
                // Test curvature over a few cm, separately from the fine rim.
                float focal=.5*grid.y*length(float3(VP._12,VP._22,VP._32));
                int stepPx=(int)clamp(round(.047*size*focal/max(.05,viewZ)),3,48);
                dx=int2(stepPx,0);dy=dx.yx;
                float4 wide=float4(Scene.Load(int3(min(xy+dx,top),0)),Scene.Load(int3(max(xy-dx,0),0)),
                                   Scene.Load(int3(min(xy+dy,top),0)),Scene.Load(int3(max(xy-dy,0),0)));
                if(Params.w>0)wide=1-wide;
                float2 curve=abs((wide.xz-depth)+(wide.yw-depth));
                float shape=smoothstep(.00035,.0025,max(curve.x,curve.y)/(size*slope));
                surface=above*reach*shape;
                outline=surface*smoothstep(.035,.12,(farthest-depth)/slope);
            }
        }
        else clip(gap+bias);
        // Air touching a visible character or the floor dissolves at the
        // intersection. Never let an opaque staff turn into a ghost.
        if(i.effect.x>1.5 && (i.effect.x<12.5 || i.effect.x>14.5) && depth<.9999999 && slope>1e-9)
            visibility=smoothstep(0,1,(gap+bias)/(slope*(i.effect.x>5.5?.09:.033)));
    }
    [branch] if(i.effect.x>22.5)return stormSprite(i)*visibility;
    [branch] if(i.effect.x>21.5)return veilLight(i,outline,surface)*lerp(visibility,1,max(outline,surface));
    [branch] if(i.effect.x>6.5)return thunder(i)*visibility;
    if(i.effect.x>1.5)return flowEffect(i)*visibility;
    float4 s=Albedo.Sample(LinearClamp,i.uv);
    if(CameraAndSprite.w<0)return lacquer(i,s.rgb);
    if(CameraAndSprite.w>0)
    {
        float a=saturate(s.r*Dye.w);
        clip(a-.008);
        return float4(sqrt(max(0,Dye.rgb*1.15)),a);
    }
    float3 N=normalize(i.normal);
    float3 V=normalize(CameraAndSprite.xyz-i.world);
    float3 L=normalize(float3(.65,1,.38));
    float diffuse=.7+.25*saturate(dot(N,L))+.1*N.y;
    float rim=pow(1-saturate(abs(dot(N,V))),3);
    float spec=pow(saturate(dot(N,normalize(L+V))),24);
    float3 color=s.rgb*diffuse+float3(.088,.103,.125)*rim+.13*spec;
    return float4(color,Dye.a);
}
