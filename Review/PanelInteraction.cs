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
    private PanelPrefs Presentation()=>new(config.KitChosen,config.Enabled,config.InertialTravel,
        config.Idle,config.IdleSeconds,config.Volume,config.HeightCm,config.Kit==Catalog.GilbertaId,loadingKit);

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
            if(before.Gilberta!=after.Gilberta)
            {
                FlushChoice();
                ChooseKit(after.Gilberta?Catalog.GilbertaId:Catalog.DefaultId);
                return;
            }
            config.KitChosen=after.Chosen;
            config.Enabled=after.Enabled;
            config.InertialTravel=after.Inertia;
            config.Idle=after.Idle;
            config.IdleSeconds=after.Delay;
            config.Volume=after.Volume;
            if(before.Height!=after.Height)config.HeightCm=after.Height;
            if(before.Enabled!=after.Enabled || before.Idle!=after.Idle || before.Inertia!=after.Inertia)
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
                var before=Presentation();
                var prefs=before;
                bool dragging=false;
                Zone over=Zone.None,focus=Zone.None;
                ImGui.SetCursorScreenPos(origin);
                ImGui.InvisibleButton("##KinesisMove",new Vector2(1194,52)*scale);
                if(ImGui.IsItemActive())menuAt+=io.MouseDelta;
                if(ImGui.IsItemHovered()||ImGui.IsItemActive())ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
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
                            prefs=menu.Drag(z,prefs,(io.MousePos.X-origin.X)/scale);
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
                Accept(before,prefs,dragging);
                if(menu.Closed)ClosePanel();
                prefs=Presentation();
                menu.Advance(io.DeltaTime,prefs,over);
                surface.Render(controls,origin,scale,menu,prefs,Activity(),focus);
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
