using System.Numerics;
using System.Runtime.InteropServices;
using Kinesis;
using TerraFX.Interop.DirectX;

internal static unsafe partial class Program
{
    // Render a foreground silhouette and floor, with deliberately stale rows
    // outside the active viewport. Incorrect sampling can both expose the
    // portion behind the actor and hide a section of the staff in mid-air.
    private static ID3D11ShaderResourceView* DepthMask(uint w,uint h,uint aw,uint ah,bool reversed,bool filled)
    {
        var pixels=new float[w*h];
        for(uint y=0;y<h;y++)
        for(uint x=0;x<w;x++)
        {
            bool block=x<aw && y<ah?(x>=.43f*aw && x<.57f*aw || y>=.58f*ah || x>=.72f*aw && y<ah/2):filled;
            pixels[x+y*w]=block==reversed?1:0;
        }
        return UploadDepth(pixels,w,h);
    }

    private static ID3D11ShaderResourceView* UploadDepth(float[] pixels,uint w,uint h)
    {
        Check(pixels.Length==w*h,"depth size");
        D3D11_TEXTURE2D_DESC desc=new(){Width=w,Height=h,MipLevels=1,ArraySize=1,SampleDesc=new(){Count=1},
            Format=DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT,Usage=D3D11_USAGE.D3D11_USAGE_IMMUTABLE,
            BindFlags=(uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE};
        ID3D11Texture2D* tex=null;ID3D11ShaderResourceView* result=null;
        fixed(float* p=pixels)
        {
            D3D11_SUBRESOURCE_DATA src=new(){pSysMem=p,SysMemPitch=w*4};
            Marshal.ThrowExceptionForHR(device->CreateTexture2D(&desc,&src,&tex));
        }
        try{Marshal.ThrowExceptionForHR(device->CreateShaderResourceView((ID3D11Resource*)tex,null,&result));}
        finally{tex->Release();}
        return result;
    }

    private static void TestViewport(MotionBank bank,Performance show)
    {
        using var gpu=new GpuScene(show,device);
        var wide=new Vector2(3440,1440);
        Check(DepthWindow.Scene(2293,960,3440,1440,960,wide)==new DepthWindow(2293,960),"ultrawide subrect");
        Check(DepthWindow.Scene(3440,1440,3440,1440,960,wide)==new DepthWindow(2293,960),"dynamic fallback");
        Check(DepthWindow.Scene(2580,1080,3440,1440,960,wide)==new DepthWindow(2580,1080),"late scene height");
        Check(DepthWindow.Scene(0,0,0,0,0,wide)==default,"missing limits");
        int pass=0,over=0,lost=0;
        using var file=new StreamWriter(Path.Combine(folder,"depth-window.tsv"));
        file.WriteLine("side\treverse\twidth\theight\tallocatedW\tallocatedH\tpadBlocked\tlegacyThrough\tlegacyCut\tnewMismatches");
        foreach(var side in Enum.GetValues<Side>())
        foreach(bool reversed in new[]{false,true})
        {
            var v=StaffClock.Sample(bank.Staff!,1,side,1.12,-1,0,0);
            var k=v.Prop;
            var camera=Matrix4x4.CreateLookAt(k.Offset+new Vector3(3,.5f,.14f),k.Offset-new Vector3(0,0,.35f),Vector3.UnitY);
            var proj=Matrix4x4.CreatePerspectiveFieldOfView(.44f,16f/9,.1f,200);
            if(reversed){proj.M33=-1-proj.M33;proj.M43=-proj.M43;}
            var pose=new StagePose(new(Node.Stride,1,1,67,v),Matrix4x4.Identity,k.Left,k.Right,1,default,Quaternion.Identity);
            const uint width=768,height=432;
            var good=new byte[width*height];var padded=new byte[width*height];var bad=new byte[width*height];
            foreach(var (aw,ah) in new[]{(320u,180u),(384u,216u),(480u,270u)})
            {
                void Draw(ID3D11ShaderResourceView* src,DepthWindow grid,byte[] dst)
                {
                    Check(gpu.Draw(context,src,pose,camera,proj,width,height,camera*proj,grid)!=0,"missing scene layer");
                    Pixels(gpu,"",dst);
                }
                var tight=DepthMask(aw,ah,aw,ah,reversed,false);
                try{Draw(tight,default,good);}
                finally{tight->Release();}
                Check(good.Count(v=>v>64)>250,"bad viewport reference");
                foreach(bool filled in new[]{false,true})
                {
                    var large=DepthMask(640,360,aw,ah,reversed,filled);
                    try
                    {
                        Draw(large,default,bad);
                        var grid=DepthWindow.Scene(aw,ah,640,360,ah,new(1920,1080));
                        Draw(large,grid,padded);
                    }
                    finally{large->Release();}
                    int front=0,missing=0,diff=0;
                    for(int i=0;i<good.Length;i++)
                    {
                        if(good[i]>32 && bad[i]==0)missing++;
                        if(good[i]==0 && bad[i]>32)front++;
                        if(good[i]!=padded[i])diff++;
                    }
                    file.WriteLine($"{side}\t{reversed}\t{aw}\t{ah}\t640\t360\t{filled}\t{front}\t{missing}\t{diff}");
                    Check(diff==0,$"Viewport shifted {diff} pixels");
                    pass++;over+=front;lost+=missing;
                }
            }
        }
        Check(over>200 && lost>200,"Old full-size read was not exercised");
        Console.WriteLine($"OK active depth viewport: {pass} cases, full-allocation sampling exposed {over} and hid {lost} pixels, exact subrect matches.");
    }
}
