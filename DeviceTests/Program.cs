using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using Kinesis;

internal static unsafe partial class Program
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

    private static int Pixels(GpuScene stage,string label,byte[]? coverage=null,byte[]? rgba=null)
    {
        D3D11_TEXTURE2D_DESC d;stage.Target->GetDesc(&d);
        d.Usage=D3D11_USAGE.D3D11_USAGE_STAGING;d.BindFlags=0;
        d.CPUAccessFlags=(uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
        ID3D11Texture2D* cpu=null;
        Marshal.ThrowExceptionForHR(device->CreateTexture2D(&d,null,&cpu));
        var bytes=new byte[d.Width*d.Height*4];int k=0;
        bool dump=label.StartsWith("zh-",StringComparison.Ordinal);
        var straight=rgba??(dump?new byte[bytes.Length]:null);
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
                        if(straight!=null)new ReadOnlySpan<byte>(pixel,4).CopyTo(straight.AsSpan(off,4));
                        if(coverage!=null)coverage[off/4]=pixel[3];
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
        if(dump)File.WriteAllBytes(Path.Combine(folder,label+"-layer.rgba"),straight!);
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

    private static void TestFlight(MotionBank bank,Performance data)
    {
        using var gpu=new GpuScene(data,device);
        var clear=Occluder(1,1,false);
        var near=Occluder(0,0,false);
        var half=Occluder(1,0,true);
        var back=Occluder(0,1,true);
        try
        {
            foreach(Side side in Enum.GetValues<Side>())
            {
                var take=bank.Staff![side];
                var body=take.Body.At(1,Foot.Peet);
                var k=take.At(body);
                var v=new AerialFrame(1,side,1,-1,body,body,0,1,1,0,0,k);
                var time=new PerformanceTime(Node.Stride,1,1,60,v);
                var pose=new StagePose(time,Matrix4x4.Identity,k.Left,k.Right,1,default,Quaternion.Identity);
                var eye=k.Offset+new Vector3(3,.35f,0);
                var view=Matrix4x4.CreateLookAt(eye,k.Offset,Vector3.UnitY);
                var projection=Matrix4x4.CreatePerspectiveFieldOfView(.41f,2,.02f,20);
                int Draw(ID3D11ShaderResourceView* depth,string label)
                {
                    Check(pose.Time.VisibleScene && gpu.Draw(context,depth,pose,view,projection,1152,576,view*projection)!=0,
                        "missing glide render "+side);
                    Check(gpu.HasSolid && gpu.HasMarkers && Vector3.Distance(gpu.FirstPoint,k.Offset)<.00001f,"missing prop pass");
                    return Pixels(gpu,label);
                }
                int open=Draw(clear,"staff-"+side);
                int split=Draw(half,"");
                int hidden=Draw(near,"");
                projection.M33=-1-projection.M33;projection.M43=-projection.M43;
                int reverse=Draw(back,"");
                Console.WriteLine($"GPU staff {side} visible {open}, split {split}/{reverse}, hidden {hidden}.");
                Check(open>1800 && split>200 && split<open && Math.Abs(reverse-split)<18 && hidden==0,"flight occlusion");
                var released=pose with{Time=time with{Aerial=v with{Release=.55f,Opacity=0}}};
                Check(!released.Time.VisibleScene && gpu.Draw(context,null,released,view,projection,1152,576)==0,"late rider");
                Check(gpu.Draw(context,null,pose with{Time=new(Node.Story,1,1,120)},view,projection,1152,576)==0,
                    "unintended show props");
            }
        }
        finally{clear->Release();near->Release();half->Release();back->Release();}
    }
    // Render down the axis, the projection that used to drop every effect.
    // Compare against an identical unlit solid, plus a foreground depth mask.
    private static void TestAxial(MotionBank bank,Performance show,bool antialias)
    {
        using var gpu=new GpuScene(show,device,antialias);
        var clear=Occluder(1,1,false);
        var block=Occluder(0,0,false);
        try
        {
            var take=bank.Staff![Side.Right];
            var body=take.Body.At(1,Foot.Peet);
            var k=take.At(body);
            var ride=new AerialFrame(1,Side.Right,1,-1,body,body,0,1,1,0,0,k);
            var hub=k.Offset+Vector3.Transform(new Vector3(.018f,.781f,.002f),k.Rotation);
            var tangent=Vector3.Transform(Vector3.UnitY,k.Rotation);
            var up=Vector3.Transform(Vector3.UnitZ,k.Rotation);
            var projection=Matrix4x4.CreatePerspectiveFieldOfView(.34f,1,.02f,20);
            Check(gpu.Samples==(antialias?4u:1u),"Unexpected test coverage");
            foreach(int direction in new[]{1,-1})
            {
                var view=Matrix4x4.CreateLookAt(hub+direction*3*tangent,hub,up);
                int Draw(ID3D11ShaderResourceView* depth,float weight,string name)
                {
                    var t=new PerformanceTime(Node.Stride,1,1,60,ride with{Weight=weight});
                    var pose=new StagePose(t,Matrix4x4.Identity,k.Left,k.Right,1,default,Quaternion.Identity);
                    Check(gpu.Draw(context,depth,pose,view,projection,512,512)!=0,"Failed axial draw");
                    Check(gpu.HasSolid && gpu.HasMarkers==(weight>0),"Missing axial draw pass");
                    return Pixels(gpu,name);
                }
                var plain=Draw(clear,0,"");
                var bright=Draw(clear,1,$"axial-{gpu.Samples}-{direction}");
                int hidden=Draw(block,1,"");
                Console.WriteLine($"GPU axial {gpu.Samples}x side {direction} solid {plain}, lit {bright}, hidden {hidden}.");
                Check(plain>100 && bright>plain+300 && hidden==0,"Missing axial flare or failed depth mask");
            }
        }
        finally{clear->Release();block->Release();}
    }
    private static void TestPhoto(MotionBank bank,Performance data)
    {
        using var gpu=new GpuScene(data,device);
        var clear=Occluder(1,1,false);
        var blocked=Occluder(0,0,false);
        try
        {
            int views=0,min=int.MaxValue;
            var projection=Matrix4x4.CreatePerspectiveFieldOfView(.64f,1.5f,.06f,45);
            foreach(Side side in Enum.GetValues<Side>())
            {
                // One paused instant. Orbit and roll the camera, turn the
                // clone, reposition and tilt the pelvis without changing time.
                var ride=StaffClock.Sample(bank.Staff!,18,side,6.3,-1,0,0);
                var time=new PerformanceTime(Node.Stride,18,1,378,ride);
                var k=ride.Prop;
                for(int i=0;i<12;i++)
                {
                    var axis=Quaternion.CreateFromYawPitchRoll(i*.09f,.18f,-.22f);
                    var root=Matrix4x4.CreateScale(1.08f)*Matrix4x4.CreateRotationY(.35f*i)*
                        Matrix4x4.CreateTranslation(17.15f+i*.15f,-3.2f,9.6f);
                    Vector3 centre=new(.15f,1.3f,.05f);
                    Vector3 Local(Vector3 v)=>centre+Vector3.Transform(v,axis);
                    var pose=new StagePose(time,root,Local(k.Left),Local(k.Right),i+1,centre,axis,Photo:true);
                    var target=Vector3.Transform(Local(k.Offset),root);
                    var view=Matrix4x4.CreateLookAt(target+new Vector3(MathF.Cos(i*.72f)*3.65f,
                        .55f*MathF.Sin(i),MathF.Sin(i*.72f)*3.65f),target,Vector3.UnitY)*Matrix4x4.CreateRotationZ(i*.12f);
                    Check(gpu.Draw(context,clear,pose,view,projection,720,480,view*projection)!=0 &&
                        gpu.HasSolid && gpu.HasMarkers && Vector3.Distance(gpu.FirstPoint,target)<.000035f,
                        "Paused GPose broke the seat in an orbit");
                    Check(gpu.WindBatches==1 && gpu.WindInstances is >25 and <StaffLight.Capacity,
                        "Expected a single wind batch");
                    int visible=Pixels(gpu,i is 0 or 7?$"photo-{side}-{i}":"");
                    min=Math.Min(min,visible);
                    Check(visible>130 && gpu.Draw(context,blocked,pose,view,projection,720,480,view*projection)!=0 &&
                        Pixels(gpu,"")==0,"GPose orbit / occlusion");
                    views++;
                }
            }
            Console.WriteLine($"OK GPose WARP: {views} frozen orbit views, minimum {min} visible, all hidden behind depth.");
        }
        finally{clear->Release();blocked->Release();}
    }

    public static void Main(string[] args)
    {
        folder=Path.GetFullPath(args[0]);Directory.CreateDirectory(folder);
        using var pack=new AssetPack(Path.Combine(AppContext.BaseDirectory,"AssetTestCache"));
        pack.Prepare(default,_=>{});
        pack.Activate();
        IdleChecks.Run();
        Performance data=new(new MotionBank());
        ID3D11Device* local=null;ID3D11DeviceContext* dx=null;
        Marshal.ThrowExceptionForHR(DirectX.D3D11CreateDevice(null,D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP,default,0,null,0,7,&local,null,&dx));
        device=local;context=dx;
        var bank=new MotionBank(Catalog.Gilberta);
        var show=new Performance(bank);
        try{
            TestThunder(true);TestThunder(false);
            if(args.Contains("zhuang"))return;
            PropHostChecks.Test(data,show,folder);Test(data);TestPropHandoff(data);TestFlight(bank,show);TestViewport(bank,show);TestSceneHandoff(bank,show);TestPhoto(bank,show);TestAxial(bank,show,true);TestAxial(bank,show,false);}
        finally{context->Release();device->Release();}
        using var audio=new CueAudio();
        var bed=new AudioCue(0,new byte[ThunderClock.LoopFrames*1600]);
        foreach(int offset in new[]{0,1600,bed.Pcm.Length-8})
        {
            audio.Play(bed,offset,.04f,bed);
            audio.Gain(0);audio.Stop();audio.Stop();
        }
        Console.WriteLine("OK local XAudio2 thunder attack, loop queue and focus stop (silent samples).");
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
        var ride=bank.Staff![Side.Right];
        var sample=ride.Body.At(1,Foot.Peet);
        var glide=new AerialFrame(1,Side.Right,1,-1,sample,sample,0,1,1,0,0,ride.At(sample));
        var time=new PerformanceTime(Node.Stride,1,1,60,glide);
        var sound=new AudioCue(show.Sounds[0].Start,new byte[show.Sounds[0].Pcm.Length]);
        var player=new CuePlayer(show);
        for(int pass=1;pass<=3;pass++)
        {
            var stamp=time with{Cycle=pass};
            var heard=player.Read(stamp,true);
            Check(heard.Sound==0 && heard.SkipBytes>0,"flight bed repeat");
            audio.Play(sound,heard.SkipBytes,.06f);
            Check(player.Read(stamp,false).Stop,"flight background");
            audio.Stop();
            Check(player.Read(stamp with{Frame=104},true).Resumed,"return to flight sound");
            Check(player.Read(stamp with{Frame=136,Aerial=glide with{Release=.48f}},true).Stop,"late flight sound");
        }
        Console.WriteLine("OK WARP, native/reversed depth, resize, cancellation and audio device lifecycle.");
    }
}
