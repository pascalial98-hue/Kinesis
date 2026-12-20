using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;
using static TerraFX.Interop.DirectX.D3D11_USAGE;
using static TerraFX.Interop.DirectX.D3D11_BLEND;
using static TerraFX.Interop.DirectX.D3D11_TEXTURE_ADDRESS_MODE;
using static TerraFX.Interop.DirectX.D3D11_COMPARISON_FUNC;
namespace Kinesis;

// Private render targets, commands recorded on a private deferred context.
// Only a shader resource view is exposed to Dalamud. We never replace game
// shaders, render targets or textures, and never write to scene depth.
internal sealed unsafe class GpuScene:IDisposable
{
    private readonly Performance data;
    private readonly Scene scene;
    private ID3D11Device* dev;
    private ID3D11DeviceContext* ctx;
    private ID3D11VertexShader* vs;
    private ID3D11PixelShader* ps;
    private ID3D11InputLayout* layout;
    private ID3D11SamplerState* sampler;
    private ID3D11RasterizerState* raster;
    private ID3D11DepthStencilState* solid;
    private ID3D11DepthStencilState* mask;
    private ID3D11BlendState* blend;
    private ID3D11Buffer* parameters;
    private ID3D11Texture2D* target;
    private ID3D11RenderTargetView* rtv;
    private ID3D11DepthStencilView* dsv;
    private ID3D11ShaderResourceView* view;
    private uint width,height;
    private readonly nint[] images;
    private readonly Buffers[] geometry;
    private readonly List<nint> handles=new();
    private readonly List<nint> sized=new();
    internal long Rendered {get;private set;}
    internal bool LastDepth {get;private set;}
    internal bool HasSolid {get;private set;}
    internal bool HasMarkers {get;private set;}
    internal Vector3 FirstPoint {get;private set;}
    internal nint Device=>(nint)dev;
    internal ID3D11Texture2D* Target=>target;
    private readonly record struct Buffers(nint Vertex,nint Index,uint Count,int Texture);
    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        internal Matrix4x4 Model,ViewProjection;
        internal Vector4 Tint,Eye,Screen;
    }
    private static void Check(HRESULT result)=>Marshal.ThrowExceptionForHR(result);
    private void Keep(void* p,bool dynamic=false)
    {
        if(p==null)throw new InvalidOperationException("Missing DX object");
        (dynamic?sized:handles).Add((nint)p);
    }
    private static void Free(List<nint> list)
    {
        for(int i=list.Count-1;i>=0;i--)((IUnknown*)list[i])->Release();
        list.Clear();
    }
    private static byte[] Shader(string tag)
    {
        using var s=typeof(GpuScene).Assembly.GetManifestResourceStream("Kinesis.Scene"+tag+".cso")??
            throw new InvalidDataException("Missing shader");
        var code=new byte[s.Length];s.ReadExactly(code);return code;
    }
    internal GpuScene(Performance show,ID3D11Device* device)
    {
        if(device==null || sizeof(Constants)!=176 || sizeof(MeshVertex)!=32)
            throw new InvalidOperationException("No device or invalid vertex layout");
        scene=new(show);data=show;dev=device;dev->AddRef();Keep(dev);
        images=new nint[data.Textures.Length];geometry=new Buffers[data.Models.Length+1];
        try
        {
            ID3D11DeviceContext* context=null;
            Check(dev->CreateDeferredContext(0,&context));Keep(context);ctx=context;
            CreateStates();
            for(int i=0;i<images.Length;i++)images[i]=Image(data.Textures[i]);
            for(int i=0;i<data.Models.Length;i++)geometry[i]=Upload(data.Models[i]);
            geometry[^1]=Upload(new("billboard",-1,[
                new(new(-.5f,.5f,0),Vector3.UnitZ,new(0,0)),new(new(.5f,.5f,0),Vector3.UnitZ,new(1,0)),
                new(new(.5f,-.5f,0),Vector3.UnitZ,new(1,1)),new(new(-.5f,-.5f,0),Vector3.UnitZ,new(0,1))],
                [0,1,2,0,2,3]));
        }
        catch { Dispose();throw; }
    }
    private void CreateStates()
    {
        var vx=Shader("VS");var px=Shader("PS");
        fixed(byte* v=vx, p=px, position="POSITION\0"u8, normal="NORMAL\0"u8, uv="TEXCOORD\0"u8)
        {
            ID3D11VertexShader* a=null;ID3D11PixelShader* b=null;ID3D11InputLayout* c=null;
            Check(dev->CreateVertexShader(v,(nuint)vx.Length,null,&a));Keep(a);vs=a;
            Check(dev->CreatePixelShader(p,(nuint)px.Length,null,&b));Keep(b);ps=b;
            D3D11_INPUT_ELEMENT_DESC* elements=stackalloc D3D11_INPUT_ELEMENT_DESC[3];
            elements[0]=new(){SemanticName=(sbyte*)position,Format=DXGI_FORMAT_R32G32B32_FLOAT};
            elements[1]=new(){SemanticName=(sbyte*)normal,Format=DXGI_FORMAT_R32G32B32_FLOAT,AlignedByteOffset=12};
            elements[2]=new(){SemanticName=(sbyte*)uv,Format=DXGI_FORMAT_R32G32_FLOAT,AlignedByteOffset=24};
            Check(dev->CreateInputLayout(elements,3,v,(nuint)vx.Length,&c));Keep(c);layout=c;
        }
        D3D11_BUFFER_DESC frame=new(){ByteWidth=(uint)sizeof(Constants),Usage=D3D11_USAGE_DYNAMIC,
            BindFlags=(uint)D3D11_BIND_CONSTANT_BUFFER,CPUAccessFlags=(uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE};
        ID3D11Buffer* buffer=null;Check(dev->CreateBuffer(&frame,null,&buffer));Keep(buffer);parameters=buffer;
        D3D11_SAMPLER_DESC sd=new(){Filter=D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR,
          AddressU=D3D11_TEXTURE_ADDRESS_CLAMP,AddressV=D3D11_TEXTURE_ADDRESS_CLAMP,AddressW=D3D11_TEXTURE_ADDRESS_CLAMP,
          ComparisonFunc=D3D11_COMPARISON_NEVER,MaxAnisotropy=1,MaxLOD=float.MaxValue};
        ID3D11SamplerState* sam=null;Check(dev->CreateSamplerState(&sd,&sam));Keep(sam);sampler=sam;
        D3D11_RASTERIZER_DESC rs=new(){FillMode=D3D11_FILL_MODE.D3D11_FILL_SOLID,
          CullMode=D3D11_CULL_MODE.D3D11_CULL_NONE,DepthClipEnable=true};
        ID3D11RasterizerState* rasterState=null;
        Check(dev->CreateRasterizerState(&rs,&rasterState));Keep(rasterState);raster=rasterState;
        D3D11_DEPTH_STENCIL_DESC ds=new(){DepthEnable=true,DepthFunc=D3D11_COMPARISON_LESS_EQUAL,
            DepthWriteMask=D3D11_DEPTH_WRITE_MASK.D3D11_DEPTH_WRITE_MASK_ALL};
        ID3D11DepthStencilState* z=null;
        Check(dev->CreateDepthStencilState(&ds,&z));Keep(z);solid=z;
        ds.DepthWriteMask=D3D11_DEPTH_WRITE_MASK.D3D11_DEPTH_WRITE_MASK_ZERO;
        Check(dev->CreateDepthStencilState(&ds,&z));Keep(z);mask=z;
        D3D11_BLEND_DESC bd=new();
        bd.RenderTarget[0]=new(){BlendEnable=true,SrcBlend=D3D11_BLEND_ONE,DestBlend=D3D11_BLEND_INV_SRC_ALPHA,
           BlendOp=D3D11_BLEND_OP.D3D11_BLEND_OP_ADD,SrcBlendAlpha=D3D11_BLEND_ONE,DestBlendAlpha=D3D11_BLEND_INV_SRC_ALPHA,
           BlendOpAlpha=D3D11_BLEND_OP.D3D11_BLEND_OP_ADD,RenderTargetWriteMask=15};
        ID3D11BlendState* bs=null;Check(dev->CreateBlendState(&bd,&bs));Keep(bs);blend=bs;
    }
    private nint Image(Skin texture)
    {
        D3D11_TEXTURE2D_DESC desc=Texture((uint)texture.Width,(uint)texture.Height,
            texture.Channels==4?DXGI_FORMAT_R8G8B8A8_UNORM:DXGI_FORMAT_R8_UNORM,D3D11_BIND_SHADER_RESOURCE);
        desc.Usage=D3D11_USAGE_IMMUTABLE;
        ID3D11ShaderResourceView* v=null;
        fixed(byte* p=texture.Pixels)
        {
            D3D11_SUBRESOURCE_DATA input=new(){pSysMem=p,SysMemPitch=(uint)(texture.Width*texture.Channels)};
            ID3D11Texture2D* tex=null;
            Check(dev->CreateTexture2D(&desc,&input,&tex));
            try{Check(dev->CreateShaderResourceView((ID3D11Resource*)tex,null,&v));Keep(v);}
            finally{tex->Release();}
        }
        return (nint)v;
    }
    private nint Immutable(void* memory,uint size,D3D11_BIND_FLAG type)
    {
        D3D11_BUFFER_DESC desc=new(){ByteWidth=size,Usage=D3D11_USAGE_IMMUTABLE,BindFlags=(uint)type};
        D3D11_SUBRESOURCE_DATA input=new(){pSysMem=memory};
        ID3D11Buffer* buffer=null;Check(dev->CreateBuffer(&desc,&input,&buffer));Keep(buffer);
        return (nint)buffer;
    }
    private Buffers Upload(Geometry m)
    {
        fixed(MeshVertex* v=m.Vertices)
        fixed(ushort* i=m.Indices)
            return new(Immutable(v,(uint)(sizeof(MeshVertex)*m.Vertices.Length),D3D11_BIND_VERTEX_BUFFER),
                Immutable(i,(uint)(m.Indices.Length*2),D3D11_BIND_INDEX_BUFFER),(uint)m.Indices.Length,m.Texture);
    }
    private static D3D11_TEXTURE2D_DESC Texture(uint w,uint h,DXGI_FORMAT fmt,D3D11_BIND_FLAG flags)=>
        new(){Width=w,Height=h,MipLevels=1,ArraySize=1,SampleDesc=new(){Count=1},Format=fmt,
            Usage=D3D11_USAGE_DEFAULT,BindFlags=(uint)flags};
    private void Ensure(uint w,uint h)
    {
        if(w==width && h==height)return;
        ctx->ClearState();
        Free(sized);width=height=0;
        var spec=Texture(w,h,DXGI_FORMAT_R8G8B8A8_UNORM,D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE);
        ID3D11Texture2D* t=null;
        Check(dev->CreateTexture2D(&spec,null,&t));Keep(t,true);target=t;
        ID3D11RenderTargetView* rt=null;ID3D11ShaderResourceView* rv=null;
        Check(dev->CreateRenderTargetView((ID3D11Resource*)t,null,&rt));Keep(rt,true);rtv=rt;
        Check(dev->CreateShaderResourceView((ID3D11Resource*)t,null,&rv));Keep(rv,true);view=rv;
        spec=Texture(w,h,DXGI_FORMAT_D32_FLOAT,D3D11_BIND_DEPTH_STENCIL);
        ID3D11Texture2D* depth=null;
        Check(dev->CreateTexture2D(&spec,null,&depth));Keep(depth,true);
        ID3D11DepthStencilView* zv=null;
        Check(dev->CreateDepthStencilView((ID3D11Resource*)depth,null,&zv));Keep(zv,true);dsv=zv;
        width=w;height=h;
    }
    internal nint Draw(ID3D11DeviceContext* immediate,ID3D11ShaderResourceView* depth,
        in StagePose pose,Matrix4x4 cameraView,Matrix4x4 projection,uint w,uint h,Matrix4x4? gameVP=null)
    {
        if(immediate==null || ctx==null || w<16 || h<16 || w>8192 || h>8192 ||
           !pose.Time.Valid || !Matrix4x4.Invert(cameraView,out var inv))return 0;
        var q=Quaternion.CreateFromRotationMatrix(inv);
        if(!(q.LengthSquared() is >.92f and <1.08f) || !float.IsFinite(projection.GetDeterminant()))return 0;
        int count=scene.Evaluate(pose,Quaternion.Normalize(q));
        if(count==0)return 0;
        HasSolid=HasMarkers=false;
        FirstPoint=scene.Items[0].Transform.Translation;
        Ensure(w,h);
        if(depth!=null)
        {
            D3D11_SHADER_RESOURCE_VIEW_DESC desc;
            depth->GetDesc(&desc);
            if(desc.ViewDimension!=D3D_SRV_DIMENSION.D3D11_SRV_DIMENSION_TEXTURE2D)depth=null;
        }
        LastDepth=depth!=null;
        var cf=new Constants{ViewProjection=gameVP??(cameraView*projection),
            Screen=new(1f/w,1f/h,LastDepth?1:0,projection.M43>0 && projection.M44==0?1:0)};
        Vector4 clear=Vector4.Zero;
        ctx->ClearRenderTargetView(rtv,(float*)&clear);
        ctx->ClearDepthStencilView(dsv,1,1,0);
        var rt=rtv;ctx->OMSetRenderTargets(1,&rt,dsv);
        ctx->OMSetBlendState(blend,null,uint.MaxValue);
        ctx->RSSetState(raster);
        D3D11_VIEWPORT viewport=new(){Width=w,Height=h,MaxDepth=1};
        ctx->RSSetViewports(1,&viewport);
        ctx->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->IASetInputLayout(layout);
        ctx->VSSetShader(vs,null,0);ctx->PSSetShader(ps,null,0);
        var c=parameters;ctx->VSSetConstantBuffers(0,1,&c);ctx->PSSetConstantBuffers(0,1,&c);
        var sm=sampler;ctx->PSSetSamplers(0,1,&sm);
        ctx->PSSetShaderResources(1,1,&depth);
        for(int i=0;i<count;i++)
        {
            var draw=scene.Items[i];
            bool sprite=draw.Mesh<0;
            HasSolid|=!sprite;HasMarkers|=sprite;
            var geo=geometry[sprite?geometry.Length-1:draw.Mesh];
            var vb=(ID3D11Buffer*)geo.Vertex;
            var image=(ID3D11ShaderResourceView*)images[draw.Texture];
            uint stride=(uint)sizeof(MeshVertex),offset=0;
            ctx->IASetVertexBuffers(0,1,&vb,&stride,&offset);
            ctx->IASetIndexBuffer((ID3D11Buffer*)geo.Index,DXGI_FORMAT_R16_UINT,0);
            ctx->OMSetDepthStencilState(sprite?mask:solid,0);
            ctx->PSSetShaderResources(0,1,&image);
            cf.Model=draw.Transform;cf.Tint=draw.Tint;cf.Eye=new(inv.Translation,sprite?1:0);
            D3D11_MAPPED_SUBRESOURCE map;
            Check(ctx->Map((ID3D11Resource*)parameters,0,D3D11_MAP.D3D11_MAP_WRITE_DISCARD,0,&map));
            *(Constants*)map.pData=cf;
            ctx->Unmap((ID3D11Resource*)parameters,0);
            ctx->DrawIndexed(geo.Count,0,0);
        }
        ID3D11CommandList* commands=null;
        Check(ctx->FinishCommandList(false,&commands));
        try{immediate->ExecuteCommandList(commands,true);}
        finally{commands->Release();}
        Rendered++;
        return (nint)view;
    }
    public void Dispose()
    {
        Free(sized);Free(handles);
        ctx=null;dev=null;target=null;view=null;
    }
}
