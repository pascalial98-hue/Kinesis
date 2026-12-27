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

// The device can keep a full-size allocation while the scene is rendered
// at a smaller resolution in its upper-left corner. Screen resolution and
// the size of our own drawing surface are independent of both.
internal readonly record struct DepthWindow(uint Width,uint Height)
{
    internal static DepthWindow Scene(uint actualWidth,uint actualHeight,uint allocatedWidth,
        uint allocatedHeight,uint sceneHeight,Vector2 display)
    {
        if(display.X<32 || display.Y<32 || !float.IsFinite(display.X+display.Y))return default;
        bool Plausible(uint w,uint h)=>w is >=32 and <=16384 && h is >=32 and <=16384 &&
            Math.Abs(w*display.Y-h*display.X)<=.04f*h*display.X;
        bool actual=Plausible(actualWidth,actualHeight);
        bool allocation=Plausible(allocatedWidth,allocatedHeight);
        // Trust an explicit active rectangle ahead of the global render
        // height. Some hosts instead leave the full dimensions on Texture.
        if(actual && (!allocation || actualWidth<allocatedWidth || actualHeight<allocatedHeight))
            return new(actualWidth,actualHeight);
        if(sceneHeight>=32 && sceneHeight<=16384 && sceneHeight<=display.Y*2 &&
            (!actual || sceneHeight+1<actualHeight))
        {
            uint width=(uint)MathF.Round(display.X*sceneHeight/display.Y);
            if(Plausible(width,sceneHeight) && (!allocation || width<=allocatedWidth && sceneHeight<=allocatedHeight))
                return new(width,sceneHeight);
        }
        return actual?new(actualWidth,actualHeight):default;
    }
}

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
    private ID3D11PixelShader* resolve;
    private ID3D11ShaderResourceView* color;
    private ID3D11InputLayout* layout;
    private ID3D11SamplerState* sampler;
    private ID3D11RasterizerState* raster;
    private ID3D11DepthStencilState* solid;
    private ID3D11DepthStencilState* mask;
    private ID3D11BlendState* blend,emission;
    private ID3D11Buffer* parameters,wind;
    private ID3D11Texture2D* target;
    private ID3D11RenderTargetView* layered;
    private uint coverage=1;
    private ID3D11RenderTargetView* rtv;
    private ID3D11DepthStencilView* dsv;
    private ID3D11ShaderResourceView* view;
    private uint width,height;
    private (Vector2 A,Vector2 B,uint W,uint H,int Serial,long Tick,bool Native) previousStaff;
    internal float MotionRadius {get;private set;}
    private readonly nint[] images;
    private readonly Buffers[] geometry;
    private readonly List<nint> handles=new();
    private readonly List<nint> sized=new();
    internal long Rendered {get;private set;}
    internal bool LastDepth {get;private set;}
    internal uint Samples=>coverage;
    internal bool HasSolid {get;private set;}
    internal bool HasMarkers {get;private set;}
    internal Vector3 FirstPoint {get;private set;}
    internal nint Device=>(nint)dev;
    internal ID3D11Texture2D* Target=>target;
    private readonly record struct Buffers(nint Vertex,nint Index,uint Count,int Texture);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Vertex(MeshVertex Base,Vector4 Tangent);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Parcel(Vector4 Centre,Vector4 Across,Vector4 Up,Vector4 Tint);
    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        internal Matrix4x4 Model,ViewProjection;
        internal Vector4 Tint,Eye,Screen,Flow,DepthGrid;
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
    internal GpuScene(Performance show,ID3D11Device* device,bool antialias=true)
    {
        if(device==null || sizeof(Constants)!=208 || sizeof(Parcel)!=64 || StaffLight.Capacity>64 || sizeof(MeshVertex)!=32 || sizeof(Vertex)!=48)
            throw new InvalidOperationException("No device or invalid vertex layout");
        scene=new(show);data=show;dev=device;dev->AddRef();Keep(dev);
        images=new nint[data.Textures.Length];geometry=new Buffers[data.Models.Length+1];
        try
        {
            ID3D11DeviceContext* context=null;
            Check(dev->CreateDeferredContext(0,&context));Keep(context);ctx=context;
            if(show.Layered && antialias)
            {
                // Geometry AA is optional. Never require multisampling from
                // a device without a matching private color and depth format.
                uint color=0,depth=0;
                if(dev->CheckMultisampleQualityLevels(DXGI_FORMAT_R8G8B8A8_UNORM,4,&color).Value>=0 &&
                   dev->CheckMultisampleQualityLevels(DXGI_FORMAT_D32_FLOAT,4,&depth).Value>=0 &&
                   color>0 && depth>0)coverage=4;
            }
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
        fixed(byte* v=vx, p=px, position="POSITION\0"u8, normal="NORMAL\0"u8, uv="TEXCOORD\0"u8, tangent="TANGENT\0"u8)
        {
            ID3D11VertexShader* a=null;ID3D11PixelShader* b=null;ID3D11InputLayout* c=null;
            Check(dev->CreateVertexShader(v,(nuint)vx.Length,null,&a));Keep(a);vs=a;
            Check(dev->CreatePixelShader(p,(nuint)px.Length,null,&b));Keep(b);ps=b;
            D3D11_INPUT_ELEMENT_DESC* elements=stackalloc D3D11_INPUT_ELEMENT_DESC[4];
            elements[0]=new(){SemanticName=(sbyte*)position,Format=DXGI_FORMAT_R32G32B32_FLOAT};
            elements[1]=new(){SemanticName=(sbyte*)normal,Format=DXGI_FORMAT_R32G32B32_FLOAT,AlignedByteOffset=12};
            elements[2]=new(){SemanticName=(sbyte*)uv,Format=DXGI_FORMAT_R32G32_FLOAT,AlignedByteOffset=24};
            elements[3]=new(){SemanticName=(sbyte*)tangent,Format=DXGI_FORMAT_R32G32B32A32_FLOAT,AlignedByteOffset=32};
            Check(dev->CreateInputLayout(elements,4,v,(nuint)vx.Length,&c));Keep(c);layout=c;
        }
        if(data.Layered)
        {
            var unpremultiply=Shader(coverage==4?"Resolve":"Single");
            fixed(byte* code=unpremultiply)
            {
                ID3D11PixelShader* s=null;
                Check(dev->CreatePixelShader(code,(nuint)unpremultiply.Length,null,&s));Keep(s);resolve=s;
            }
        }
        D3D11_BUFFER_DESC frame=new(){ByteWidth=(uint)sizeof(Constants),Usage=D3D11_USAGE_DYNAMIC,
            BindFlags=(uint)D3D11_BIND_CONSTANT_BUFFER,CPUAccessFlags=(uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE};
        ID3D11Buffer* buffer=null;Check(dev->CreateBuffer(&frame,null,&buffer));Keep(buffer);parameters=buffer;
        if(data.Layered)
        {
            frame.ByteWidth=(uint)(64*sizeof(Parcel));
            buffer=null;Check(dev->CreateBuffer(&frame,null,&buffer));Keep(buffer);wind=buffer;
        }
        D3D11_SAMPLER_DESC sd=new(){Filter=data.HasStaff?D3D11_FILTER.D3D11_FILTER_ANISOTROPIC:D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR,
          AddressU=D3D11_TEXTURE_ADDRESS_CLAMP,AddressV=D3D11_TEXTURE_ADDRESS_CLAMP,AddressW=D3D11_TEXTURE_ADDRESS_CLAMP,
          ComparisonFunc=D3D11_COMPARISON_NEVER,MaxAnisotropy=data.HasStaff?4u:1u,MaxLOD=float.MaxValue};
        ID3D11SamplerState* sam=null;Check(dev->CreateSamplerState(&sd,&sam));Keep(sam);sampler=sam;
        D3D11_RASTERIZER_DESC rs=new(){FillMode=D3D11_FILL_MODE.D3D11_FILL_SOLID,
          CullMode=D3D11_CULL_MODE.D3D11_CULL_NONE,DepthClipEnable=true,MultisampleEnable=coverage>1};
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
        if(data.HasThunder)
        {
            // Screen the local light contributions before unpremultiplying.
            // A green afterglow cannot darken a white core. Keep coverage
            // in the normal alpha channel and leave the game target alone.
            bd.RenderTarget[0].DestBlend=D3D11_BLEND_INV_SRC_COLOR;
            bs=null;Check(dev->CreateBlendState(&bd,&bs));Keep(bs);emission=bs;
        }
    }
    private nint Image(Skin texture)
    {
        var format=texture.Format switch
        {
            Blocks.Normal=>DXGI_FORMAT_BC5_UNORM,Blocks.Linear=>DXGI_FORMAT_BC7_UNORM,
            Blocks.Srgb=>DXGI_FORMAT_BC7_UNORM_SRGB,
            _=>texture.Channels==4?DXGI_FORMAT_R8G8B8A8_UNORM:DXGI_FORMAT_R8_UNORM
        };
        var desc=Texture((uint)texture.Width,(uint)texture.Height,format,D3D11_BIND_SHADER_RESOURCE);
        desc.Usage=D3D11_USAGE_IMMUTABLE;
        desc.MipLevels=(uint)texture.Levels;
        ID3D11ShaderResourceView* v=null;
        var input=stackalloc D3D11_SUBRESOURCE_DATA[texture.Levels];
        fixed(byte* p=texture.Pixels)
        {
            int offset=0;
            for(int level=0;level<texture.Levels;level++)
            {
                input[level]=new(){pSysMem=p+offset,SysMemPitch=(uint)texture.Pitch(level)};
                offset+=texture.Bytes(level);
            }
            if(offset!=texture.Pixels.Length)throw new InvalidDataException("Texture length");
            ID3D11Texture2D* tex=null;
            Check(dev->CreateTexture2D(&desc,input,&tex));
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
        var vertices=new Vertex[m.Vertices.Length];
        for(int j=0;j<vertices.Length;j++)
            vertices[j]=new(m.Vertices[j],m.Tangents?[j]??new Vector4(1,0,0,1));
        fixed(Vertex* v=vertices)
        fixed(ushort* i=m.Indices)
            return new(Immutable(v,(uint)(sizeof(Vertex)*m.Vertices.Length),D3D11_BIND_VERTEX_BUFFER),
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
        if(data.Layered)
        {
            spec.SampleDesc.Count=coverage;
            ID3D11Texture2D* ms=null;
            Check(dev->CreateTexture2D(&spec,null,&ms));Keep(ms,true);
            Check(dev->CreateRenderTargetView((ID3D11Resource*)ms,null,&rt));Keep(rt,true);layered=rt;
            Check(dev->CreateShaderResourceView((ID3D11Resource*)ms,null,&rv));Keep(rv,true);color=rv;
        }
        Check(dev->CreateShaderResourceView((ID3D11Resource*)t,null,&rv));Keep(rv,true);view=rv;
        spec=Texture(w,h,DXGI_FORMAT_D32_FLOAT,D3D11_BIND_DEPTH_STENCIL);
        spec.SampleDesc.Count=coverage;
        ID3D11Texture2D* depth=null;
        Check(dev->CreateTexture2D(&spec,null,&depth));Keep(depth,true);
        ID3D11DepthStencilView* zv=null;
        Check(dev->CreateDepthStencilView((ID3D11Resource*)depth,null,&zv));Keep(zv,true);dsv=zv;
        width=w;height=h;
    }
    // Run the first shader dispatch in the private target, before the
    // real transition. Never enqueue this image in ImGui, request Alpha,
    // tick a performance or advance sound. The reserved serial isolates
    // the wake history from the first live/GPose pose.
    internal void PrimeThunder(ID3D11DeviceContext* immediate,ThunderLibrary library,uint w,uint h)
    {
        if(!data.HasThunder || Rendered!=0 || immediate==null || w<16 || h<16 || w>8192 || h>8192)return;
        const int warmSerial=-1;
        var a=ThunderClock.Sample(library,warmSerial,Side.Left,.055,-1,0,ThunderMode.Surge);
        var pose=new StagePose(new(Node.Stride,warmSerial,1,0,a),Matrix4x4.Identity,default,default,0);
        var view=Matrix4x4.CreateLookAt(new Vector3(0,1.2f,8),new Vector3(0,.8f,0),Vector3.UnitY);
        var projection=Matrix4x4.CreatePerspectiveFieldOfView(.80f,(float)w/h,.1f,90);
        Draw(immediate,null,pose,view,projection,w,h);
    }
    internal nint Draw(ID3D11DeviceContext* immediate,ID3D11ShaderResourceView* depth,
        in StagePose pose,Matrix4x4 cameraView,Matrix4x4 projection,uint w,uint h,Matrix4x4? gameVP=null,DepthWindow depthWindow=default,bool nativeProps=false)
    {
        if(immediate==null || ctx==null || w<16 || h<16 || w>8192 || h>8192 ||
           !pose.Time.Valid || !Matrix4x4.Invert(cameraView,out var inv))return 0;
        var q=Quaternion.CreateFromRotationMatrix(inv);
        if(!(q.LengthSquared() is >.92f and <1.08f) || !float.IsFinite(projection.GetDeterminant()))return 0;
        HasSolid=HasMarkers=false;
        int count=scene.Evaluate(pose,Quaternion.Normalize(q),nativeProps);
        if(count==0)return 0;
        FirstPoint=scene.Items[0].Transform.Translation;
        Ensure(w,h);
        if(depth!=null)
        {
            D3D11_SHADER_RESOURCE_VIEW_DESC desc;
            depth->GetDesc(&desc);
            if(desc.ViewDimension!=D3D_SRV_DIMENSION.D3D11_SRV_DIMENSION_TEXTURE2D)depth=null;
        }
        LastDepth=depth!=null;
        // A native shaft writes the game depth. When no sampleable depth
        // is available, let the scene stand alone instead of overlaying
        // unoccluded particles on the rider.
        bool windOnly=data.HasStaff && nativeProps;
        if(windOnly && (!LastDepth || count<=1))return 0;
        var cf=new Constants{ViewProjection=gameVP??(cameraView*projection),
            Screen=new(1f/w,1f/h,LastDepth?1:0,projection.M43>0 && projection.M44==0?1:0),
            DepthGrid=new(depthWindow.Width,depthWindow.Height,projection.M44==0?Math.Abs(projection.M43):0,0)};
        Vector4 clear=Vector4.Zero;
        ctx->ClearRenderTargetView(rtv,(float*)&clear);
        ctx->ClearDepthStencilView(dsv,1,1,0);
        var rt=data.Layered?layered:rtv;
        if(data.Layered)ctx->ClearRenderTargetView(rt,(float*)&clear);
        ctx->OMSetRenderTargets(1,&rt,dsv);
        ctx->OMSetBlendState(pose.Time.Aerial.IsThunder && emission!=null?emission:blend,null,uint.MaxValue);
        ctx->RSSetState(raster);
        D3D11_VIEWPORT viewport=new(){Width=w,Height=h,MaxDepth=1};
        ctx->RSSetViewports(1,&viewport);
        ctx->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->IASetInputLayout(layout);
        ctx->VSSetShader(vs,null,0);ctx->PSSetShader(ps,null,0);
        var c=parameters;ctx->VSSetConstantBuffers(0,1,&c);ctx->PSSetConstantBuffers(0,1,&c);
        var sm=sampler;ctx->PSSetSamplers(0,1,&sm);
        ctx->PSSetShaderResources(1,1,&depth);
        if(data.HasStaff)
        {
            var maps=stackalloc ID3D11ShaderResourceView*[3];
            for(int j=0;j<3;j++)maps[j]=(ID3D11ShaderResourceView*)images[1+j];
            ctx->PSSetShaderResources(2,3,maps);
        }
        WindBatches=WindInstances=0;
        for(int i=windOnly?1:0;i<count;i++)
        {
            var draw=scene.Items[i];
            bool sprite=draw.Mesh<0;
            HasSolid|=!sprite;HasMarkers|=sprite;
            var geo=geometry[sprite?geometry.Length-1:draw.Mesh];
            var vb=(ID3D11Buffer*)geo.Vertex;
            var image=(ID3D11ShaderResourceView*)images[draw.Texture];
            uint stride=(uint)sizeof(Vertex),offset=0;
            ctx->IASetVertexBuffers(0,1,&vb,&stride,&offset);
            ctx->IASetIndexBuffer((ID3D11Buffer*)geo.Index,DXGI_FORMAT_R16_UINT,0);
            ctx->OMSetDepthStencilState(sprite || data.HasThunder && draw.Mesh>=2?mask:solid,0);
            ctx->PSSetShaderResources(0,1,&image);
            cf.Model=draw.Transform;cf.Tint=draw.Tint;cf.Eye=new(inv.Translation,sprite?1:data.HasStaff?-1:0);
            bool parcels=data.Layered && sprite;
            bool rigged=data.HasThunder && draw.Mesh is >=0 and <3;
            if(rigged)UploadSkin(data.Thunder!.Widgets[draw.Mesh],draw.Phase);
            cf.Flow=new((int)draw.Light,draw.Phase,pose.Time.Aerial.Age,parcels?1:rigged?-1:0);
            D3D11_MAPPED_SUBRESOURCE map;
            Check(ctx->Map((ID3D11Resource*)parameters,0,D3D11_MAP.D3D11_MAP_WRITE_DISCARD,0,&map));
            *(Constants*)map.pData=cf;
            ctx->Unmap((ID3D11Resource*)parameters,0);
            if(parcels)
            {
                // Keep translucent ordering. Batch only consecutive sprites
                // that share one texture. Pose matrices reuse b1 between batches.
                int batch=1;
                while(batch<64 && i+batch<count && scene.Items[i+batch].Mesh<0 &&
                      scene.Items[i+batch].Texture==draw.Texture)batch++;
                UploadWind(i,batch);
                ctx->DrawIndexedInstanced(geo.Count,(uint)batch,0,0,0);
                WindInstances+=batch;WindBatches++;i+=batch-1;
                continue;
            }
            ctx->DrawIndexed(geo.Count,0,0);
        }
        if(data.Layered)Composite(cf.ViewProjection,pose,windOnly);
        ID3D11CommandList* commands=null;
        Check(ctx->FinishCommandList(false,&commands));
        try{immediate->ExecuteCommandList(commands,true);}
        finally{commands->Release();}
        Rendered++;
        return (nint)view;
    }
    internal int WindInstances {get;private set;}
    internal int WindBatches {get;private set;}
    private void UploadSkin(WidgetRig rig,float phase)
    {
        if(wind==null || rig.Bones is <1 or >64 || !(phase>=0 && phase<=rig.Keys.Length-1))
            throw new InvalidDataException("Widget palette");
        int start=rig.Sample(phase,out var w)*rig.Bones;
        D3D11_MAPPED_SUBRESOURCE map;
        Check(ctx->Map((ID3D11Resource*)wind,0,D3D11_MAP.D3D11_MAP_WRITE_DISCARD,0,&map));
        try
        {
            var p=(Parcel*)map.pData;
            for(int j=0;j<rig.Bones;j++)
            {
                var m=Articulation.At(rig.BonesAt[start+j],rig.BonesAt[start+rig.Bones+j],w);
                p[j]=new(m.X,m.Y,m.Z,default);
            }
        }
        finally{ctx->Unmap((ID3D11Resource*)wind,0);}
        var b=wind;ctx->VSSetConstantBuffers(1,1,&b);
    }
    private void UploadWind(int first,int count)
    {
        if(wind==null || count is <1 or >64)throw new InvalidOperationException("Wind buffer count");
        D3D11_MAPPED_SUBRESOURCE map;
        Check(ctx->Map((ID3D11Resource*)wind,0,D3D11_MAP.D3D11_MAP_WRITE_DISCARD,0,&map));
        try
        {
            var p=(Parcel*)map.pData;
            for(int i=0;i<count;i++)
            {
                ref readonly var d=ref scene.Items[first+i];
                if(d.Mesh>=0 || d.Texture!=scene.Items[first].Texture || data.HasStaff && d.Texture!=6)throw new InvalidDataException("Mixed staff pass");
                var m=d.Transform;
                p[i]=new(new(m.Translation,d.Phase),new(m.M11,m.M12,m.M13,(float)d.Light),
                         new(m.M21,m.M22,m.M23,0),d.Tint);
            }
        }
        finally{ctx->Unmap((ID3D11Resource*)wind,0);}
        var b=wind;
        ctx->VSSetConstantBuffers(1,1,&b);
    }

    // Resolve only a rectangle around the projected prop and particles.
    // Rendering into a private premultiplied surface then dividing once
    // prevents black fringes after straight-alpha ImGui composition.
    // Winding trails are drawn after the game post-process. Infer a short
    // shutter from the two projected endpoints. Never reuse old color or
    // carry exposure over a kit/renderer switch, camera cut or paused photo.
    private void Exposure(ref Constants frame,Matrix4x4 vp,in StagePose pose,bool native)
    {
        var last=previousStaff;
        previousStaff=default;MotionRadius=0;
        if(pose.Photo || pose.Stamp<=0)return;
        var m=scene.Items[0].Transform*vp;
        Vector2 Project(float y)
        {
            var p=Vector4.Transform(new Vector4(0,y,0,1),m);
            if(!(p.W>.08f))return new(float.NaN);
            return new((.5f+.5f*p.X/p.W)*width,(.5f-.5f*p.Y/p.W)*height);
        }
        var a=Project(-.72f);var b=Project(.72f);
        if(!float.IsFinite((a+b).LengthSquared()))return;
        previousStaff=(a,b,width,height,pose.Time.Aerial.Serial,pose.Stamp,native);
        if(last.Tick<=0 || last.W!=width || last.H!=height || last.Native!=native ||
           last.Serial!=pose.Time.Aerial.Serial || pose.Stamp<=last.Tick)return;
        float dt=(float)System.Diagnostics.Stopwatch.GetElapsedTime(last.Tick,pose.Stamp).TotalSeconds;
        if(dt is <.001f or >.090f || Vector2.DistanceSquared(last.A,a)>.09f*height*height ||
           Vector2.DistanceSquared(last.B,b)>.09f*height*height)return;
        Vector2 Offset(Vector2 pixels)
        {
            float len=pixels.Length();
            float radius=Math.Clamp((len-.65f)*.0032f/dt,0,Math.Clamp(height*.0023f,1.2f,3.1f));
            return pixels*(radius/Math.Max(.001f,len));
        }
        var first=Offset(a-last.A);var second=Offset(b-last.B);
        MotionRadius=Math.Max(first.Length(),second.Length());
        if(MotionRadius<.15f)return;
        var axis=b-a;
        var line=axis/Math.Max(36,axis.LengthSquared());
        frame.Tint=new(first,second.X,second.Y);
        frame.Eye=new(a,line.X,line.Y);
        frame.Screen=new(width-1,height-1,1,0);
    }
    private void Composite(Matrix4x4 vp,in StagePose pose,bool native)
    {
        Vector2 min=Vector2.One,max=-Vector2.One;
        for(int i=0;i<scene.Count;i++)
        {
            var item=scene.Items[i];
            var m=item.Transform*vp;
            var ext=item.Mesh<0?new Vector3(.5f,.5f,0):data.HasThunder?new Vector3(item.Mesh==2?5f:2.7f):new Vector3(.14f,1.01f,.14f);
            for(int j=0;j<(item.Mesh<0?4:8);j++)
            {
                var corner=new Vector3((j&1)==0?-1:1,(j&2)==0?-1:1,(j&4)==0?-1:1)*ext;
                var p=Vector4.Transform(new Vector4(corner,1),m);
                if(!(p.W>.001f)){min=-Vector2.One;max=Vector2.One;break;}
                var xy=new Vector2(p.X,p.Y)/p.W;
                min=Vector2.Min(min,xy);max=Vector2.Max(max,xy);
            }
        }
        Vector2 pad=new(4f/width,4f/height);
        min=Vector2.Max(min-pad,-Vector2.One);
        max=Vector2.Min(max+pad,Vector2.One);
        var span=max-min;var mean=(min+max)*.5f;
        if(!(span.X>0 && span.Y>0))return;
        var c=new Constants{Model=Matrix4x4.CreateScale(span.X,span.Y,1)*Matrix4x4.CreateTranslation(mean.X,mean.Y,.5f),
                            ViewProjection=Matrix4x4.Identity};
        if(data.HasStaff)Exposure(ref c,vp,pose,native);
        var rt=rtv;ctx->OMSetRenderTargets(1,&rt,null);
        ctx->OMSetBlendState(null,null,uint.MaxValue);
        ctx->PSSetShader(resolve,null,0);
        var image=color;ctx->PSSetShaderResources(coverage==4?5u:0u,1,&image);
        var quad=geometry[^1];var vb=(ID3D11Buffer*)quad.Vertex;
        uint stride=(uint)sizeof(Vertex),offset=0;
        ctx->IASetVertexBuffers(0,1,&vb,&stride,&offset);
        ctx->IASetIndexBuffer((ID3D11Buffer*)quad.Index,DXGI_FORMAT_R16_UINT,0);
        D3D11_MAPPED_SUBRESOURCE map;
        Check(ctx->Map((ID3D11Resource*)parameters,0,D3D11_MAP.D3D11_MAP_WRITE_DISCARD,0,&map));
        *(Constants*)map.pData=c;
        ctx->Unmap((ID3D11Resource*)parameters,0);
        ctx->DrawIndexed(quad.Count,0,0);
    }
    public void Dispose()
    {
        Free(sized);Free(handles);
        ctx=null;dev=null;target=null;view=null;
    }
}
