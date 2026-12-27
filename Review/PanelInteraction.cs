using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Kinesis;

public sealed unsafe partial class Plugin
{
    private readonly PanelModel menu=new();
    private readonly PanelCanvas surface=new();
    private bool savePending,positioned,reportedSurface;
    private Vector2 menuAt;
    private float loadingFor;
    private static readonly string[] RegionIds=Enum.GetNames<Zone>().Select(x=>"##kinesis-"+x).ToArray();
    private static readonly string[] GearIds=Enumerable.Range(0,GearsetPage.Last+1).Select(x=>"##kinesis-gear-"+x).ToArray();
    private void ReadGearsets()
    {
        var page=menu.Gearsets;
        page.Owner=HasGearsetOwner;
        var n=page.Owner?CurrentGearset:0;
        page.Equipped=n is >=1 and <=GearsetPage.Slots?n:0;
        if(!page.Open)return;
        if(!page.Loaded || page.Version!=RulesVersion)
        {
            page.Loaded=true;
            page.Version=RulesVersion;
            page.Rules=GearRules;
            page.Start=0;
            page.Edit(-1);
        }
        page.Conflict=page.Owner?RuleConflict(page.Editing,page.Entry):-1;
    }
    private void GearsetAction(int id)
    {
        var page=menu.Gearsets;
        if(!page.Can(id))return;
        bool confirm=page.Confirm;
        page.Confirm=false;
        switch(id)
        {
            case GearsetPage.CurrentButton:
                page.Entry=(string.IsNullOrWhiteSpace(page.Entry)?"":page.Entry+",")+page.Equipped;
                page.Revision++;
                break;
            case GearsetPage.Back:page.Toggle();return;
            case GearsetPage.Add:page.Edit(-1);break;
            case GearsetPage.Prev:page.Start-=GearsetPage.Rows;break;
            case GearsetPage.Next:page.Start+=GearsetPage.Rows;break;
            case GearsetPage.Clear:
                if(!confirm){page.Confirm=true;return;}
                DeleteRule(page.Editing);
                break;
            case GearsetPage.Save:
                int index=page.Editing<0?page.Rules.Count:page.Editing;
                if(SaveRule(page.Editing,page.Entry,page.Target))
                {
                    ReadGearsets();
                    if(index<page.Rules.Count)page.Edit(index);
                }
                break;
            case < GearsetPage.FirstKit:page.Edit(page.Start+id-GearsetPage.FirstRow);break;
            default:page.Target=Catalog.Kits[id-GearsetPage.FirstKit].Id;break;
        }
        ReadGearsets();
    }
    private static void GearsetInput(GearsetPage page,float width,float height)
    {
        // Reject invalid text as a whole. Filtering or truncating "1000"
        // to "100" could silently edit a different binding.
        ImGui.SetNextItemWidth(width);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(10,MathF.Max(1,(height-ImGui.GetFontSize())*.5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding,0f);
        ImGui.PushStyleColor(ImGuiCol.FrameBg,0xfff4f4f2u);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered,0xffe7eaeau);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive,0xffffffffu);
        ImGui.PushStyleColor(ImGuiCol.Text,0xff20201du);
        ImGui.PushStyleColor(ImGuiCol.TextSelectedBg,0xff80d7ffu);
        try
        {
            ImGui.PushID(page.Revision);
            try
            {
                if(ImGui.InputText("##kinesis-gearset-number",ref page.Entry,4096,ImGuiInputTextFlags.AutoSelectAll))
                    page.Confirm=false;
            }
            finally{ImGui.PopID();}
        }
        finally{ImGui.PopStyleColor(5);ImGui.PopStyleVar(2);}
    }
    private void GearsetButtons(Vector2 origin,float scale)
    {
        var page=menu.Gearsets;
        page.Hot=0;
        for(int id=1;id<=GearsetPage.Last;id++)
        {
            if(!page.Can(id))continue;
            var box=GearsetPage.Bounds(id);
            ImGui.SetCursorScreenPos(origin+new Vector2(box.X,box.Y)*scale);
            bool hit=ImGui.Button(GearIds[id],new Vector2(box.W,box.H)*scale);
            if(ImGui.IsItemFocused() && ImGui.GetIO().NavVisible)page.Hot=id;
            if(ImGui.IsItemHovered() || ImGui.IsItemActive())
            {
                page.Hot=id;ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
            if(!hit)continue;
            GearsetAction(id);
            break;
        }
    }
    private PanelPrefs Presentation()=>new(config.KitChosen,config.Enabled,config.InertialTravel,
        config.Idle,config.IdleSeconds,config.Volume,config.HeightCm,config.Kit switch
        {
            Catalog.GilbertaId=>PanelTheme.Gilberta,
            Catalog.ZhuangId=>PanelTheme.Zhuang,
            _=>PanelTheme.Kelubi
        },loadingKit,config.ThunderEnabled);

    private void FlushChoice()
    {
        if(!savePending)return;
        pi.SavePluginConfig(config);
        savePending=false;
    }
    private void ClosePanel()
    {
        panel=false;loadingFor=0;
        FlushChoice();
    }

    private void Accept(PanelPrefs before,PanelPrefs after,bool dragging)
    {
        if(after!=before)
        {
            if(before.Theme!=after.Theme)
            {
                FlushChoice();
                ChooseKit(after.Zhuang?Catalog.ZhuangId:after.Gilberta?Catalog.GilbertaId:Catalog.DefaultId);
                return;
            }
            config.KitChosen=after.Chosen;
            config.Enabled=after.Enabled;
            config.InertialTravel=after.Inertia;
            config.Idle=after.Idle;
            config.ThunderEnabled=after.ThunderEnabled;
            config.IdleSeconds=after.Delay;
            config.Volume=after.Volume;
            if(before.Height!=after.Height)config.HeightCm=after.Height;
            if(before.Enabled!=after.Enabled || before.Idle!=after.Idle || before.Inertia!=after.Inertia || before.ThunderEnabled!=after.ThunderEnabled)
            {
                Save();savePending=false;
            }
            else savePending=true;
        }
        if(!dragging)FlushChoice();
    }

    private void ThemedPanel(ImTextureID controls)
    {
        var viewport=ImGui.GetMainViewport();
        float scale=PanelModel.WindowScale(ImGui.GetFontSize(),viewport.WorkSize.X,viewport.WorkSize.Y);
        Vector2 size=new(MathF.Ceiling(PanelModel.W*scale),MathF.Ceiling(PanelModel.H*scale));
        Vector2 start=viewport.WorkPos;
        Vector2 room=Vector2.Max(Vector2.Zero,viewport.WorkSize-size);
        if(!positioned){menuAt=start+.5f*room;positioned=true;}
        menuAt=Vector2.Clamp(menuAt,start,start+room);
        ImGui.SetNextWindowSize(size,ImGuiCond.Always);
        ImGui.SetNextWindowPos(menuAt,ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize,0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding,0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,Vector2.Zero);
        try
        {
            const ImGuiWindowFlags flags=ImGuiWindowFlags.NoDecoration|ImGuiWindowFlags.NoDocking|
                ImGuiWindowFlags.NoSavedSettings|ImGuiWindowFlags.NoMove|ImGuiWindowFlags.NoBackground|
                ImGuiWindowFlags.NoScrollWithMouse;
            bool active=ImGui.Begin("Kinesis · 律动###KinesisLibrary",flags);
            try
            {
                if(!active)return;
                Vector2 origin=ImGui.GetWindowPos();
                var io=ImGui.GetIO();
                var pointer=(io.MousePos-origin)/scale;
                if(ImGui.IsWindowHovered())menu.Aim(pointer.X,pointer.Y);
                else menu.RestPointer();
                var before=Presentation();
                ReadGearsets();
                bool edit=menu.Gearsets.Open;
                var prefs=before;
                bool dragging=false;
                Zone over=Zone.None,focus=Zone.None;
                var link=PanelModel.Bounds(Zone.Gearsets);
                void DragHeader(string id,float x,float width)
                {
                    ImGui.SetCursorScreenPos(origin+new Vector2(x,0)*scale);
                    ImGui.InvisibleButton(id,new Vector2(width,52)*scale);
                    if(ImGui.IsItemActive())menuAt+=io.MouseDelta;
                    if(ImGui.IsItemHovered()||ImGui.IsItemActive())ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
                }
                DragHeader("##KinesisMove",0,link.X);
                DragHeader("##KinesisMoveEnd",link.Right,1194-link.Right);
                if(ImGui.IsWindowFocused() && !ImGui.IsAnyItemActive() && ImGui.IsKeyPressed(ImGuiKey.Escape,false))
                    menu.Escape();
                for(Zone z=Zone.Close;z<Zone.Count;z++)
                {
                    if(!menu.Can(z,prefs))continue;
                    var box=PanelModel.Bounds(z);
                    ImGui.SetCursorScreenPos(origin+new Vector2(box.X,box.Y)*scale);
                    // Use native hit testing, active-item capture and keyboard focus. The
                    // opaque art pass below replaces the host's generic button chrome.
                    bool hit=ImGui.Button(RegionIds[(int)z],new Vector2(box.W,box.H)*scale);
                    bool mouse=ImGui.IsItemHovered(),held=ImGui.IsItemActive();
                    bool key=ImGui.IsItemFocused() && io.NavVisible;
                    if(key)focus=z;
                    bool slider=z is Zone.DelayTrack or Zone.VolumeTrack or Zone.HeightTrack;
                    if(mouse||held)
                    {
                        over=z;
                        ImGui.SetMouseCursor(slider?ImGuiMouseCursor.ResizeEw:ImGuiMouseCursor.Hand);
                    }
                    if(slider)
                    {
                        if(held && ImGui.IsMouseDown(ImGuiMouseButton.Left))
                        {
                            dragging=true;
                            prefs=menu.Drag(z,prefs,pointer.X);
                        }
                        else if(key)
                        {
                            if(ImGui.IsKeyPressed(ImGuiKey.LeftArrow,true))prefs=menu.Nudge(z,prefs,-1);
                            if(ImGui.IsKeyPressed(ImGuiKey.RightArrow,true))prefs=menu.Nudge(z,prefs,1);
                        }
                    }
                    else if(hit)
                    {
                        prefs=menu.Click(z,prefs);
                        break;
                    }
                }
                if(menu.Gearsets.Open)
                {
                    if(edit)GearsetButtons(origin,scale);
                    else ReadGearsets();
                }
                Accept(before,prefs,dragging);
                if(menu.Closed)ClosePanel();
                prefs=Presentation();
                menu.Advance(io.DeltaTime,prefs,over);
                surface.Render(controls,origin,scale,menu,prefs,Activity(),focus);
                if(menu.Gearsets.Open)
                {
                    var field=GearsetPage.Field;
                    ImGui.SetCursorScreenPos(origin+new Vector2(field.X,field.Y)*scale);
                    GearsetInput(menu.Gearsets,field.W*scale,field.H*scale);
                }
                if(!reportedSurface)
                {
                    reportedSurface=true;
                    log.Information($"Kinesis settings ready. Library={!menu.InKit}, scale={scale:F2}, kit={bank.Kit.Id}.");
                }
            }
            finally{ImGui.End();}
        }
        finally{ImGui.PopStyleVar(4);}
    }

}
