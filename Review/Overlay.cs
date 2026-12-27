using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using TerraFX.Interop.DirectX;
using KernelDevice=FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device;
using SceneCameraManager=FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CameraManager;
namespace Kinesis;

public sealed unsafe partial class Plugin
{
    private GpuScene? gpu;
    private bool graphicsFailure,probeLogged;
    private int seenLayers;
    private int drewCycle,drewSession;
    private void ReleaseGraphics()
    {
        gpu?.Dispose();gpu=null;
    }
    private void DrawStage()
    {
        if(graphicsFailure || !current.Active)return;
        // Prepare the selected flight on a steady ground stride. Visible
        // output still requires a matched, recent pose.
        bool warmup=(show.HasStaff || show.HasThunder) && gpu==null && !current.Aerial.Active &&
            current.Input.Binding.Gait==Gait.Sprint && current.Motion.MovingFor>=1 &&
            current.State.Node==Node.Stride && !current.Input.Travel.Stop;
        if(!warmup)
        {
            if(current.Aerial.Active)
            {
                if(current.Aerial.Opacity<=.002f)return;
            }
            else if(show.HasStaff || current.State.Group!=Branch.Performance ||
                current.Input.Input!=StrideKey.None || current.Input.AutoRun || current.Motion.Moving)return;
        }
        var pose=visual.PerformancePose();
        if(!warmup && (!pose.Time.Matches(current) || !pose.Time.VisibleScene))return;
        try
        {
            var kernel=KernelDevice.Instance();
            var mgr=SceneCameraManager.Instance();
            var control=Control.Instance();
            if(kernel==null || kernel->D3D11DeviceContext==null || mgr==null || mgr->CurrentCamera==null || control==null)
            {
                if(!probeLogged)log.Information($"Kinesis stage missing device={kernel==null || kernel->D3D11DeviceContext==null}, camera={mgr==null || mgr->CurrentCamera==null}, control={control==null}.");
                probeLogged=true;return;
            }
            var camera=mgr->CurrentCamera;
            if(camera->RenderCamera==null)return;
            var context=(ID3D11DeviceContext*)kernel->D3D11DeviceContext;
            if(gpu==null)
            {
                ID3D11Device* d=null;context->GetDevice(&d);
                if(d==null)return;
                try{gpu=new(show,d);}
                finally{d->Release();}
            }
            var viewport=ImGui.GetMainViewport();
            Vector2 size=viewport.Size,origin=viewport.Pos;
            if(size.X<32 || size.Y<32)return;
            float scale=Math.Min(1,2560/Math.Max(size.X,size.Y));
            if(warmup)
            {
                if(bank.Thunder is {} library)
                    gpu.PrimeThunder(context,library,(uint)(size.X*scale),(uint)(size.Y*scale));
                return;
            }
            var targets=RenderTargetManager.Instance();
            var texture=targets==null?null:targets->DepthStencil;
            var depth=texture==null?null:(ID3D11ShaderResourceView*)texture->D3D11ShaderResourceView;
            var depthWindow=texture==null?default:DepthWindow.Scene(texture->ActualWidth,texture->ActualHeight,
                texture->AllocatedWidth,texture->AllocatedHeight,targets->RenderHeight,size);
            Matrix4x4 vp=control->ViewProjectionMatrix, projection=camera->RenderCamera->ProjectionMatrix;
            Vector3 eye=camera->Position,at=camera->LookAtVector;
            var ray=at-eye;
            Matrix4x4 view=camera->ViewMatrix;
            // The graphics view can be an affine 4x3 matrix. The packed last
            // column is padding, not part of the camera transform.
            float rawW=view.M44;
            view.M14=view.M24=view.M34=0;
            view.M44=1;
            if(!Matrix4x4.Invert(view,out _) && ray.LengthSquared()>.00001f)
                view=Matrix4x4.CreateLookAt(eye,at,Math.Abs(Vector3.Normalize(ray).Y)>.995f?Vector3.UnitZ:Vector3.UnitY);
            if(!probeLogged)
            {
                probeLogged=true;
                if(texture!=null)log.Information($"Kinesis depth viewport {depthWindow.Width}x{depthWindow.Height}, texture={texture->ActualWidth}x{texture->ActualHeight}, allocation={texture->AllocatedWidth}x{texture->AllocatedHeight}, sceneH={targets->RenderHeight}.");
                log.Information($"Kinesis stage view {size.X:F0}x{size.Y:F0}, w={rawW:F2}, viewDet={view.GetDeterminant():F2}, vpDet={vp.GetDeterminant():F4}, p={projection.M33:F5}/{projection.M43:F5}/{projection.M44:F3}, depth={depth!=null}.");
            }
            if(!float.IsFinite(vp.GetDeterminant()) || Math.Abs(vp.GetDeterminant())<1e-10f)return;
            nint picture=gpu.Draw(context,depth,pose,view,projection,(uint)(size.X*scale),(uint)(size.Y*scale),vp,depthWindow,
                propSession?.Owns(pose)==true);
            if(picture==0)return;
            if(pose.Time.Aerial.IsThunder)
            {
                lightningDraw=System.Diagnostics.Stopwatch.GetTimestamp();
                lightningSession=pose.Time.Serial;lightningPhoto=pose.Photo;
            }
            ImGui.GetBackgroundDrawList(viewport).AddImage(new ImTextureID(picture),origin,origin+size);
            if(drewCycle!=pose.Time.Cycle || drewSession!=pose.Time.Serial)
            {
                seenLayers=0;drewCycle=pose.Time.Cycle;drewSession=pose.Time.Serial;
            }
            int layers=(gpu.HasSolid?(pose.Time.Frame<4500?1:2):0)|(gpu.HasMarkers?4:0);
            if((seenLayers&layers)!=layers)
            {
                seenLayers|=layers;
                var clip=Vector4.Transform(new Vector4(gpu.FirstPoint,1),vp);
                log.Information($"Kinesis stage cycle={drewCycle} frame={pose.Time.Frame:F1} object={gpu.HasSolid}, marker={gpu.HasMarkers}, ndc={clip.X/clip.W:F3}/{clip.Y/clip.W:F3}/{clip.Z/clip.W:F6}, w={clip.W:F3}, sceneDepth={gpu.LastDepth}.");
            }
        }
        catch(Exception e)
        {
            graphicsFailure=true;
            ReleaseGraphics();
            log.Error(e,"Kinesis could not draw the local performance. Movement remains enabled.");
        }
    }
}
