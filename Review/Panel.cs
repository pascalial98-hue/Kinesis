using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;

namespace Kinesis;

public sealed unsafe partial class Plugin
{
    private ISharedImmediateTexture? sheet;
    private bool panelUnavailable;
    private void LoadPlate(ITextureProvider textures)
    {
        try
        {
            var assembly=typeof(Plugin).Assembly;
            sheet=textures.GetFromManifestResource(assembly,"Kinesis.Skin.Atlas.png");
        }
        catch(Exception e){BasicPanel(e);}
    }
    private void BasicPanel(Exception e)
    {
        if(panelUnavailable)return;
        panelUnavailable=true;
        log.Warning(e,"Kinesis could not load the panel art. Using standard controls.");
    }
    private NowPlaying Activity()
    {
        bool story=current.State.Node==Node.Story;
        int cycle=story?current.Cycle:0;
        float phase=story?current.Tree.Action.Seconds/bank.Theatre.Story.Duration:0;
        if(loadingKit || kitNotice!=null)return new(loadingKit?"正在加载套装":kitNotice!,0,0,false);
        return new(failed?"已退回游戏动作":state,cycle,phase,
            config.Enabled && !failed && !other && visual.RecentRig,silent,graphicsFailure,story&&!visual.FaceReady);
    }

    private void Draw()
    {
        if(disposed)return;
        if(config.Enabled && !failed && !other && (config.Idle || current.Staff.Active || show.HasStaff && gpu==null))DrawStage();
        if(!panel)return;
        if(gui.GameUiHidden){FlushChoice();return;}
        if(panelUnavailable){StandardPanel();return;}
        try
        {
            var skin=sheet?.GetWrapOrDefault();
            if(skin==null)
            {
                loadingFor+=Math.Clamp(ImGui.GetIO().DeltaTime,0,.1f);
                if(loadingFor>=1.0f)StandardPanel();
                return;
            }
            loadingFor=0;
            ThemedPanel(skin.Handle);
        }
        catch(Exception e){BasicPanel(e);}
    }

    private void StandardPanel()
    {
        bool open=ImGui.Begin("Kinesis · 律动###KinesisBasic",ref panel,ImGuiWindowFlags.AlwaysAutoResize);
        try
        {
            if(open)
            {
                var before=Presentation();
                ImGui.TextUnformatted(before.Enabled?"主题资源暂不可用":"已暂停 · 主题资源暂不可用");
                bool enabled=config.Enabled,drive=config.InertialTravel,idle=config.Idle;
                ImGui.Checkbox("全局开关",ref enabled);
                var next=before with {Enabled=enabled};
                if(enabled && !before.Loading)
                {
                    if((!before.Chosen || before.Gilberta) && ImGui.Button("选择小刻"))
                        next=next with {Chosen=true,Gilberta=false};
                    if((!before.Chosen || !before.Gilberta) && ImGui.Button("选择洁尔佩塔"))
                        next=next with {Chosen=true,Gilberta=true};
                }
                if(!next.ShowTheme || before.Loading || next!=before)
                {
                    Accept(before,next,false);
                    menu.Open(Presentation());
                    if(loadingKit || kitNotice!=null)ImGui.TextUnformatted(Activity().Status);
                    return;
                }
                ImGui.TextUnformatted(bank.Kit.Title);
                if(before.Gilberta)ImGui.TextUnformatted("连续疾跑 3 秒后乘杖飞行");
                if(!menu.InKit)menu.Open(next);
                float delay=config.IdleSeconds,height=before.Height;
                int volume=config.Volume;
                ImGui.BeginDisabled(!enabled);
                try
                {
                    ImGui.Checkbox("惯性移动",ref drive);
                    ImGui.SliderFloat("高度微调",ref height,-HeightTrim.LimitCm,HeightTrim.LimitCm,"%.1f cm");
                    if(ImGui.Button("高度归零"))height=0;
                    ImGui.Checkbox("待机演出",ref idle);
                    if(idle)
                    {
                        ImGui.SliderFloat("站立等待",ref delay,1,15,"%.1f 秒");
                    }
                    if(idle || before.Gilberta)ImGui.SliderInt(before.Gilberta?"飞行音量":"演出音量",ref volume,0,100,"%d%%");
                }
                finally{ImGui.EndDisabled();}
                Accept(before,new(before.Chosen,enabled,drive,idle,Math.Clamp(delay,1,15),Math.Clamp(volume,0,100),HeightTrim.Clamp(height),before.Gilberta),ImGui.IsAnyItemActive());
                ImGui.TextUnformatted(Activity().Status);
            }
        }
        finally{ImGui.End();if(!panel)FlushChoice();}
    }
}
