using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using Kinesis;

internal static unsafe class Program
{
    private static ID3D11Device* device;
    private static ID3D11DeviceContext* context;
    private static string folder="";
    private static void Check(bool ok,string message)
    {if(!ok)throw new InvalidOperationException(message);}
    private static ID3D11ShaderResourceView* Occluder(float background,float foreground,bool split)
    {
        float* f=stackalloc float[2]{foreground,split?background:foreground};
        D3D11_TEXTURE2D_DESC desc=new(){Width=2,Height=1,MipLevels=1,ArraySize=1,SampleDesc=new(){Count=1},
           Format=DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT,Usage=D3D11_USAGE.D3D11_USAGE_IMMUTABLE,
           BindFlags=(uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE};
        D3D11_SUBRESOURCE_DATA src=new(){pSysMem=f,SysMemPitch=8};
        ID3D11Texture2D* tex=null;ID3D11ShaderResourceView* v=null;
        Marshal.ThrowExceptionForHR(device->CreateTexture2D(&desc,&src,&tex));
        try{Marshal.ThrowExceptionForHR(device->CreateShaderResourceView((ID3D11Resource*)tex,null,&v));}
        finally{tex->Release();}
        return v;
    }

    private static int Pixels(GpuScene stage,string label)
    {
        D3D11_TEXTURE2D_DESC d;stage.Target->GetDesc(&d);
        d.Usage=D3D11_USAGE.D3D11_USAGE_STAGING;d.BindFlags=0;
        d.CPUAccessFlags=(uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
        ID3D11Texture2D* cpu=null;
        Marshal.ThrowExceptionForHR(device->CreateTexture2D(&d,null,&cpu));
        var bytes=new byte[d.Width*d.Height*4];int k=0;
        try
        {
            context->CopyResource((ID3D11Resource*)cpu,(ID3D11Resource*)stage.Target);
            D3D11_MAPPED_SUBRESOURCE map;
            Marshal.ThrowExceptionForHR(context->Map((ID3D11Resource*)cpu,0,D3D11_MAP.D3D11_MAP_READ,0,&map));
            try
            {
                for(int y=0;y<d.Height;y++)
                {
                    var pixel=(byte*)map.pData+y*map.RowPitch;
                    for(int x=0;x<d.Width;x++,pixel+=4)
                    {
                        int off=4*(int)(y*d.Width+x);
                        if(pixel[3]>32)k++;
                        for(int j=0;j<3;j++)bytes[off+j]=(byte)((pixel[j]*pixel[3]+(48+j*7)*(255-pixel[3]))/255);
                        bytes[off+3]=255;
                    }
                }
            }
            finally{context->Unmap((ID3D11Resource*)cpu,0);}
        }
        finally{cpu->Release();}
        if(label!="")File.WriteAllBytes(Path.Combine(folder,label+".rgba"),bytes);
        return k;
    }
    private static void Test(Performance data)
    {
        using var gpu=new GpuScene(data,device);
        var clear=Occluder(1,1,false);
        var closer=Occluder(0,0,false);
        var half=Occluder(1,0,true);
        var reverse=Occluder(0,1,true);
        D3D11_VIEWPORT vp=new(){Width=712,Height=517,MaxDepth=1};
        context->RSSetViewports(1,&vp);
        try
        {
            foreach(var (id,f,focus,range) in new (string,int,Vector3,float)[]{
              ("jar",3045,new(-.0113f,1.114f,.101f),.23f),
              ("blade",5297,new(-.2814f,.8185f,-.025f),.39f),
              ("cup",5297,new(.239f,1.493f,.077f),.21f),
              ("bulb",4769,new(-.216f,1.684f,.216f),.32f)})
            {
                StagePose pose=new(new(Node.Story,2,2,f),Matrix4x4.Identity,new(4),new(4),1);
                Vector3 eye=focus+new Vector3(.4f,.23f,1.5f);
                var view=Matrix4x4.CreateLookAt(eye,focus,Vector3.UnitY);
                var projection=Matrix4x4.CreateOrthographic(range,range,.01f,10);
                int Draw(ID3D11ShaderResourceView* depth,string name)
                {
                    Check(gpu.Draw(context,depth,pose,view,projection,512,512)!=0,"missing draw "+id);
                    return Pixels(gpu,name);
                }
                int open=Draw(clear,id);
                int split=Draw(half,"");
                int none=Draw(closer,"");
                Console.WriteLine($"GPU {id}: visible {open}, occluded half {split}, hidden {none}");
                Check(open>420 && split>0 && split<open && none==0,"occlusion "+id);
                if(id=="jar")
                {
                    projection=Matrix4x4.CreatePerspectiveFieldOfView(.16f,1,.02f,20f);
                    int standard=Draw(half,"");
                    projection.M33=-1-projection.M33;projection.M43=-projection.M43;
                    int reversed=Draw(reverse,"");
                    Console.WriteLine($"Perspective depth standard {standard} / reversed {reversed}");
                    Check(standard>2000 && Math.Abs(standard-reversed)<16,"projection");
                }
            }
            uint n=1;D3D11_VIEWPORT restored;context->RSGetViewports(&n,&restored);
            Check(n==1 && restored.Width==712 && restored.Height==517,"host state not restored");
            Check(gpu.Draw(context,clear,default,Matrix4x4.Identity,Matrix4x4.Identity,512,512)==0,"cancel did not clear prop");
            Check(gpu.Draw(context,null,new(new(Node.Story,3,3,3045),Matrix4x4.Identity,new(4),new(4),1),
                  Matrix4x4.Identity,Matrix4x4.Identity,318,250)!=0 && !gpu.LastDepth,"resize/standalone");
        }
        finally{clear->Release();closer->Release();half->Release();reverse->Release();}
    }
    public static void Main(string[] args)
    {
        folder=Path.GetFullPath(args[0]);Directory.CreateDirectory(folder);
        Performance data=new(new MotionBank());
        ID3D11Device* local=null;ID3D11DeviceContext* dx=null;
        Marshal.ThrowExceptionForHR(DirectX.D3D11CreateDevice(null,D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP,default,0,null,0,7,&local,null,&dx));
        device=local;context=dx;
        try{Test(data);}
        finally{context->Release();device->Release();}
        using var audio=new CueAudio();
        for(int i=0;i<3;i++)
        {
            // Submit zeros only. Test the exact offsets and lifetimes with no audible output.
            var muted=new AudioCue(data.Sounds[i].Start,new byte[data.Sounds[i].Pcm.Length]);
            var cursor=new CuePlayer(data);
            var t=new PerformanceTime(Node.Story,3,2,muted.Start+.25f);
            for(int step=0;step<6;step++)
            {
                var pulse=cursor.Read(t,true);
                Check(pulse.Sound==i && (step==0 || pulse.Resumed) && pulse.SkipBytes>0,"device seek");
                audio.Play(muted,pulse.SkipBytes,.075f);
                Check(cursor.Read(t,false).Stop,"background transition");
                audio.Gain(0);audio.Stop();audio.Stop();
                t=t with{Frame=t.Frame+21.5f};
            }
        }
        Console.WriteLine("OK WARP, native/reversed depth, resize, cancellation and audio device lifecycle.");
    }
}
