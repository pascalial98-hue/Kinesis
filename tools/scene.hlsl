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
    float4 world=mul(float4(v.p,1),Model);
    o.color=Dye;
    o.effect=Flow.xy;
    [branch] if(Flow.w>.5)
    {
        Parcel a=air[instance];
        world=float4(a.centre.xyz+a.across.xyz*v.p.x+a.up.xyz*v.p.y,1);
        o.color=a.tint;
        o.effect=float2(a.across.w,a.centre.w);
    }
    float4 q=mul(world,VP);
    if(Params.w>0)q.z=q.w-q.z;
    o.clip=q;o.world=world.xyz;
    o.normal=mul(v.n,(float3x3)Model);
    o.tangent=float4(mul(v.tangent.xyz,(float3x3)Model),v.tangent.w);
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

float4 PS(Payload i): SV_Target
{
    float visibility=1;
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
        clip(gap+bias);
        // Air touching a visible character or the floor dissolves at the
        // intersection. Never let an opaque staff turn into a ghost.
        if(i.effect.x>1.5 && depth<.9999999 && slope>1e-9)
            visibility=smoothstep(0,1,(gap+bias)/(slope*(i.effect.x>5.5?.09:.033)));
    }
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
