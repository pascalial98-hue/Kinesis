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
        if(failed)return new("已退回游戏动作",0,0,false);
        if(loadingKit)return new("正在加载套装",0,0,false);
        if(issue?.Code is "K02" or "K04" or "K05")return new("套装加载失败",0,0,false);
        return new(state,cycle,phase,
            config.Enabled && !failed && !other &&
            (visual.RecentRig || current.Aerial.IsThunder && visual.PerformancePose().Time.Matches(current)),
            silent,graphicsFailure,story&&!current.Input.Binding.Paw&&!visual.FaceReady);
    }

    private void Draw()
    {
        if(disposed)return;
        if(!prepared)
        {
            if(gui.GameUiHidden || !panel && (hidePreparation || startupIssue==null && Environment.TickCount64-preparationStart<500))return;
            var action=PackPanel.Draw(startup.Progress, startupIssue, startupIssue==null?"":CopyLabel(startupIssue),panel);
            if(action==PackAction.Close){hidePreparation=true;ClosePanel();}
            else if(action==PackAction.Retry)BeginPreparation();
            else if(action==PackAction.Copy && startupIssue is {} error)CopyReport(error);
            return;
        }
        if(config.Enabled && !failed && !other && (config.Idle || current.Aerial.Active || (show.HasStaff || show.HasThunder) && gpu==null))DrawStage();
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


    private static void WriteReport(string text)=>ImGui.SetClipboardText(text);
    private void StandardPanel()
    {
        bool open=ImGui.Begin("Kinesis · 律动###KinesisBasic",ref panel,ImGuiWindowFlags.AlwaysAutoResize);
        try
        {
            if(open)
            {
                var before=Presentation();
                if(issue is {} report)
                {
                    ImGui.TextUnformatted(report.Code+"   "+report.Summary);
                    ImGui.TextUnformatted(report.Advice);
                    if(ImGui.Button(CopyLabel(report)+"###KinesisReportBasic"))CopyReport(report);
                }
                ImGui.TextUnformatted(before.Enabled?"主题资源暂不可用":"已暂停 · 主题资源暂不可用");
                bool enabled=config.Enabled,drive=config.InertialTravel,idle=config.Idle,thunder=before.ThunderEnabled,skip=before.SkipEnabled;
                ImGui.Checkbox("全局开关",ref enabled);
                if(ImGui.Checkbox(ShareName,ref config.ShareIdle03))Save();
                if(ImGui.IsItemHovered())ImGui.SetTooltip(ShareTooltip);
                ImGui.TextUnformatted(ShareScope);
                ImGui.TextUnformatted(ShareJoinWarning);
                ImGui.TextUnformatted(ShareLoopWarning);
                if(config.ShareIdle03)ImGui.TextUnformatted(ShareLabel+" · 可能同步给多个配对方");
                var next=before with {Enabled=enabled};
                if(ImGui.CollapsingHeader("装备联动"))
                {
                    var page=menu.Gearsets;
                    if(!page.Open)page.Toggle();
                    ReadGearsets();
                    void Action(int id,string label)
                    {
                        if(page.Can(id) && ImGui.Button(label+"##gear-"+id))GearsetAction(id);
                    }
                    Action(GearsetPage.Add,"添加规则");
                    for(int row=0;row<GearsetPage.Rows && row+page.Start<page.Rules.Count;row++)
                    {
                        var rule=page.Rules[row+page.Start];
                        var text=rule.Text;
                        Action(GearsetPage.FirstRow+row,"编辑  "+Catalog.Resolve(rule.Kit).Title+"  "+(text.Length>24?text[..23]+"...":text));
                    }
                    Action(GearsetPage.Prev,"上一页");
                    Action(GearsetPage.Next,"下一页");
                    ImGui.TextUnformatted(page.Editing<0?"添加规则 · 装备编号":"编辑规则 · 装备编号");
                    GearsetInput(page,ImGui.GetFontSize()*16,ImGui.GetFrameHeight());
                    ReadGearsets();
                    Action(GearsetPage.CurrentButton,"+ 当前装备 "+page.Equipped);
                    ImGui.TextUnformatted(page.Feedback);
                    for(int i=0;i<Catalog.Kits.Count;i++)
                    {
                        var item=Catalog.Kits[i];
                        if(page.Target==item.Id)ImGui.TextUnformatted("已选中 "+item.Title);
                        else Action(GearsetPage.FirstKit+i,item.Title);
                    }
                    Action(GearsetPage.Save,"保存规则");
                    Action(GearsetPage.Clear,page.Confirm?"确认删除":"删除规则");
                    ImGui.TextUnformatted("宏命令  /kinesis kit 1   ·   2   ·   3   ·   4");
                }
                else if(menu.Gearsets.Open)menu.Gearsets.Toggle();
                if(enabled && !before.Loading && !failed)
                {
                    if((!before.Chosen || before.Theme!=PanelTheme.Kelubi) && ImGui.Button("选择小刻"))
                        next=next with {Chosen=true,Theme=PanelTheme.Kelubi};
                    if((!before.Chosen || !before.Gilberta) && ImGui.Button("选择洁尔佩塔"))
                        next=next with {Chosen=true,Theme=PanelTheme.Gilberta};
                    if((!before.Chosen || !before.Zhuang) && ImGui.Button("选择庄方宜"))
                        next=next with {Chosen=true,Theme=PanelTheme.Zhuang};
                    if((!before.Chosen || !before.Rossi) && ImGui.Button("选择洛茜"))
                        next=next with {Chosen=true,Theme=PanelTheme.Rossi};
                }
                if(!next.ShowTheme || before.Loading || next!=before)
                {
                    Accept(before,next,false);
                    menu.Open(Presentation());
                    if(loadingKit)ImGui.TextUnformatted(Activity().Status);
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
                    if(before.Zhuang)ImGui.Checkbox("化雷疾行 · 连续疾跑 3 秒后触发",ref thunder);
                    if(before.Rossi)ImGui.Checkbox("轻快跳步 · 步行和慢跑时随机触发",ref skip);
                    ImGui.Checkbox("惯性移动",ref drive);
                    ImGui.SliderFloat("高度微调",ref height,-HeightTrim.LimitCm,HeightTrim.LimitCm,"%.1f cm");
                    if(ImGui.Button("高度归零"))height=0;
                    ImGui.Checkbox("待机演出",ref idle);
                    if(idle)
                    {
                        ImGui.SliderFloat("站立等待",ref delay,1,15,"%.1f 秒");
                    }
                    if(idle || before.Gilberta || before.Zhuang && thunder)ImGui.SliderInt(before.Gilberta?"飞行音量":"演出音量",ref volume,0,100,"%d%%");
                }
                finally{ImGui.EndDisabled();}
                Accept(before,new(before.Chosen,enabled,drive,idle,Math.Clamp(delay,1,15),Math.Clamp(volume,0,100),HeightTrim.Clamp(height),before.Theme,false,thunder,skip),ImGui.IsAnyItemActive());
                ImGui.TextUnformatted(Activity().Status);
            }
        }
        finally{ImGui.End();if(!panel)FlushChoice();}
    }
}
