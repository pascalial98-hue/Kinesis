cbuffer Frame : register(b0)
{
    row_major float4x4 Model;
    row_major float4x4 VP;
    float4 Dye;
    float4 CameraAndSprite;
    float4 Params; // inverse target size, use scene depth, reversed Z
};
Texture2D<float4> Albedo : register(t0);
Texture2D<float> Scene : register(t1);
SamplerState LinearClamp : register(s0);

struct VIn { float3 p: POSITION; float3 n: NORMAL; float2 uv: TEXCOORD; };
struct Payload
{
    float4 clip : SV_POSITION;
    float3 world : TEXCOORD0;
    float3 normal : TEXCOORD1;
    float2 uv : TEXCOORD2;
};
Payload VS(VIn v)
{
    Payload o;
    float4 world=mul(float4(v.p,1),Model);
    float4 q=mul(world,VP);
    if(Params.w>0)q.z=q.w-q.z;
    o.clip=q;o.world=world.xyz;
    o.normal=mul(v.n,(float3x3)Model);
    o.uv=v.uv;
    return o;
}

float4 PS(Payload i): SV_Target
{
    if(Params.z>0)
    {
        uint w,h;
        Scene.GetDimensions(w,h);
        uint2 xy=(uint2)(i.clip.xy*Params.xy*float2(w,h));
        float depth=Scene.Load(int3(xy,0));
        if(Params.w>0)depth=1-depth;
        // The held object must stay behind the fingers, face and nearby walls.
        float bias=0.0000015+abs(1-depth)*0.00048;
        clip(depth+bias-i.clip.z);
    }
    float4 s=Albedo.Sample(LinearClamp,i.uv);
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
