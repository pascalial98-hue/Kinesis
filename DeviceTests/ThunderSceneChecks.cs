using System.Numerics;
using TerraFX.Interop.DirectX;
using Kinesis;

internal static unsafe partial class Program
{
    private static void TestThunder(bool antialias)
    {
        var bank=new MotionBank(Catalog.Zhuang);
        var show=new Performance(bank);
        using var gpu=new GpuScene(show,device,antialias);
        var clear=Occluder(1,1,false);
        var blocked=Occluder(0,0,false);
        var reverse=Occluder(0,1,true);
        int views=0;
        try
        {
            const int width=640,height=400;
            gpu.PrimeThunder(context,bank.Thunder!,width,height);
            Check(gpu.Rendered==1 && !gpu.LastDepth,"private prime");
            gpu.PrimeThunder(context,bank.Thunder!,width,height);
            Check(gpu.Rendered==1,"duplicate prime");
            void View(StagePose pose,string name,Vector3 focus,Vector3 direction,float heightRange,int threshold)
            {
                var view=Matrix4x4.CreateLookAt(focus+Vector3.Normalize(direction)*3.2f,focus,Vector3.UnitY);
                var projection=Matrix4x4.CreateOrthographic(heightRange*width/height,heightRange,.015f,12);
                int Draw(ID3D11ShaderResourceView* depth,string label)
                {
                    Check(gpu.Draw(context,depth,pose,view,projection,width,height)!=0,"Missing "+name);
                    return Pixels(gpu,label);
                }
                int open=Draw(clear,antialias?"zh-"+name:"");
                Console.WriteLine($"WARP {name} ({antialias}): {open} pixels, {gpu.WindInstances} sprites in {gpu.WindBatches} batches");
                Check(open>threshold && gpu.LastDepth,"Empty Zhuang shot "+name);
                Check(gpu.WindBatches<=12,"unbounded particle batch "+name);
                Check(Draw(blocked,"")==0,"Zhuang behind occluder "+name);
                int split=Draw(reverse,"");
                Check(split>0 && split<open,"split depth "+name);
                int repeat=Draw(clear,"");
                Check(open==repeat,"paused pose is not deterministic "+name);
                views++;
            }
            foreach(var (i,f,id,span) in new[]{(0,1060,"projection",1.23f),(1,3210,"companion",1.1f),(2,2850,"silk",2.36f)})
            {
                var key=show.Thunder!.Widgets[i].At(f);
                var pose=new StagePose(new(Node.Story,2,1,f),Matrix4x4.Identity,key.Left,key.Right,1,Photo:true);
                var centre=key.Anchor+Vector3.UnitY*(i==0?.29f:0);
                View(pose,id,centre,new(.24f,.25f,1),span,340);
                Check(gpu.HasSolid,"GPU skin "+id);
            }
            foreach(var (f,id,direction) in new[]{
                (954,"fragment",new Vector3(.18f,.08f,1)),(1188,"drop",new Vector3(.26f,.18f,1)),
                (1285,"receive",new Vector3(-.28f,.34f,1)),(1432,"city",new Vector3(.68f,.66f,.86f))})
            {
                var key=show.Thunder!.Widgets[0].At(f);
                var pose=new StagePose(new(Node.Story,2,1,f),Matrix4x4.Identity,key.Left,key.Right,1,Photo:true);
                View(pose,id,key.Anchor+Vector3.UnitY*.389f,direction,1.24f,660);
            }
            foreach(var (age,exit,id) in new[]{(.084,-1d,"enter"),(1.157,-1d,"side"),(1.157,-1d,"behind"),
                (6.876,-1d,"curve"),(15.54,.038,"return"),(15.90,.4,"contact")})
            {
                var a=ThunderClock.Sample(bank.Thunder!,3,Side.Left,age,exit,0,exit<0?ThunderMode.Surge:ThunderMode.Jog);
                var pose=new StagePose(new(Node.Stride,3,1,0,a),Matrix4x4.Identity,default,default,1,Photo:true);
                var centre=id switch {"behind"=>new Vector3(0,.86f,-1.08f),"side" or "curve"=>new(0,.69f,-1.02f),
                         "contact"=>new(0,.16f,0),_=>new(0,.78f,0)};
                Vector3 v=id switch {"behind"=>new(.085f,.32f,-1),"curve"=>new(-1,.6f,.5f),_=>new(1,.17f,.09f)};
                View(pose,id,centre,v,id=="contact"?1.17f:2.18f,id=="contact"?26:120);
            }
            if(antialias)TestReentry(bank);
            TestDischarge(bank,gpu,antialias);
            TestMantle(bank,gpu,antialias,clear);
            TestMantleDepth(bank,gpu,antialias,clear);
            TestCloseLight(bank,gpu,antialias);
            Console.WriteLine($"OK Zhuang WARP: {views} shots x4, antialias={antialias}.");
        }
        finally{clear->Release();blocked->Release();reverse->Release();}
    }
}
