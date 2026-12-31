using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Character=FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace Kinesis;

internal static unsafe class GearsetReader
{
    // The active ID is zero-based. Empty and reordered slots are legal.
    // Never equip, change, save or rename anything in the game's list.
    internal static int Read()
    {
        var module=RaptureGearsetModule.Instance();
        if(module==null)return 0;
        int i=module->CurrentGearsetIndex;
        if((uint)i>=Gearsets.Max)return 0;
        var entries=module->Entries;
        foreach(ref readonly var row in entries)
        {
            int n=Gearsets.Number(i,row.Id,(row.Flags&RaptureGearsetModule.GearsetFlag.Exists)!=0);
            if(n>0)return n;
        }
        return 0;
    }
}

public sealed unsafe partial class Plugin
{
    private readonly GearsetWatch equipment=new();
    private bool gearRequest,gearReady,gearFailed;
    private int CurrentGearset=>gearReady?equipment.Number:0;
    private bool HasGearsetOwner=>gearReady && equipment.Owner!=0;
    private uint rulesRevision;
    private uint RulesVersion=>gearReady?rulesRevision:0;
    private IReadOnlyList<GearsetRule> GearRules=>HasGearsetOwner &&
        config.EquipmentRules.TryGetValue(equipment.Owner,out var rules)?rules:Array.Empty<GearsetRule>();
    private string? BoundKit(int number)=>GearsetRules.KitFor(GearRules,number);

    private void SelectKit(MotionKit kit,bool automatic)
    {
        if(failed || disposed)return;
        if(!automatic)equipment.Manual();
        if(issue?.Code is "K02" or "K04" or "K05")issue=equipmentIssue;
        if(!kits.Busy || requestTarget!=kit)requestStarted=Environment.TickCount64;
        kits.Choose(kit);
        requestTarget=kits.Busy?kit:null;
        gearRequest=automatic && kits.Busy;
        if(!kits.Busy && !config.KitChosen)
        {
            config.KitChosen=true;
            Save();savePending=false;
        }
    }
    private void CancelGearRequest()
    {
        if(gearRequest)CancelChoice();
    }
    private void ApplyEquipment()
    {
        if(!config.Enabled || CurrentGearset==0)return;
        if(Gearsets.Lookup(BoundKit(CurrentGearset)) is {} kit)SelectKit(kit,true);
        else CancelGearRequest();
    }
    private void WatchGearsets(bool logged,Character* actor)
    {
        gearReady=false;
        if(!logged)
        {
            CancelGearRequest();equipment.Reset();return;
        }
        if(actor==null || actor->ContentId==0 || gearFailed)return;
        if(equipment.Owner!=actor->ContentId){CancelGearRequest();rulesRevision++;}
        int number;
        try{number=GearsetReader.Read();}
        catch(Exception e)
        {
            gearFailed=true;
            ReportIssue("K03",e);
            equipmentIssue=issue;
            CancelGearRequest();
            log.Error(e,"Kinesis equipment list unavailable. Manual kit selection remains active.");
            return;
        }
        gearReady=true;
        if(equipment.Observe(actor->ContentId,number,Environment.TickCount64,config.Enabled))
            ApplyEquipment();
    }
    private (uint Version,int Editing,string? Text,int Conflict) lastRuleCheck;
    private int RuleConflict(int editing,string text)
    {
        if(lastRuleCheck.Version!=RulesVersion || lastRuleCheck.Editing!=editing || lastRuleCheck.Text!=text)
            lastRuleCheck=(RulesVersion,editing,text,GearsetRules.Conflict(GearRules,editing,text));
        return lastRuleCheck.Conflict;
    }
    private bool SaveRule(int editing,string text,string kitId)
    {
        if(!HasGearsetOwner)return false;
        var before=BoundKit(CurrentGearset);
        var rules=config.EquipmentRules.GetValueOrDefault(equipment.Owner)??new();
        if(!GearsetRules.Save(rules,editing,text,kitId))return false;
        return StoreRules(rules,before);
    }
    private bool DeleteRule(int editing)
    {
        var before=BoundKit(CurrentGearset);
        return HasGearsetOwner && config.EquipmentRules.TryGetValue(equipment.Owner,out var rules) &&
            GearsetRules.Delete(rules,editing) && StoreRules(rules,before);
    }
    private bool StoreRules(List<GearsetRule> rules,string? before)
    {
        if(rules.Count==0)config.EquipmentRules.Remove(equipment.Owner);
        else config.EquipmentRules[equipment.Owner]=rules;
        rulesRevision++;
        savePending=true;FlushChoice();
        if(before!=BoundKit(CurrentGearset))ApplyEquipment();
        return true;
    }
    private void ExecuteKitCommand(KitCommand command)
    {
        const string help="律动 | 用 /kinesis kit 1 切换小刻，2 为洁尔佩塔，3 为庄方宜，4 为洛茜。也可直接输入 /kinesis 洛茜。\n"+
            "/kinesis bind 1,3,8-12 2 新增一条洁尔佩塔规则。/kinesis unbind 12 单独解除 12 号。\n"+
            "/kinesis auto 应用当前装备绑定。/kinesis on 或 off 控制全局开关。";
        switch(command.Action)
        {
            case KitAction.Panel:if(panel && !folded)ClosePanel();else Open();return;
            case KitAction.On:
            case KitAction.Off:
                config.Enabled=command.Action==KitAction.On;Save();return;
            case KitAction.Help:chat.Print(help);return;
            case KitAction.Bind:
            case KitAction.Unbind:
                if(!HasGearsetOwner){chat.PrintError("律动 | 请在角色登录并结束过场或集体动作后设置绑定。");return;}
                string ids=command.Numbers!;
                if(command.Kit is {} target)
                {
                    if(SaveRule(-1,ids,target.Id))chat.Print($"律动 | 装备套装 {ids} 已绑定到{target.Title}。");
                    else chat.PrintError($"律动 | {RuleConflict(-1,ids)} 号已绑定，请在装备联动中编辑原规则。");
                }
                else
                {
                    var before=BoundKit(CurrentGearset);
                    if(config.EquipmentRules.TryGetValue(equipment.Owner,out var rules) && GearsetRules.Exclude(rules,ids))
                    {
                        StoreRules(rules,before);
                        chat.Print($"律动 | 已从绑定规则中移除 {ids}。");
                    }
                    else chat.PrintError("律动 | 这些编号没有绑定。");
                }
                return;
            case KitAction.Select:
            case KitAction.Auto:
                if(failed){chat.PrintError("律动 | 动作更新已暂停。输入 /kinesis 查看并复制诊断信息。");return;}
                if(!config.Enabled){chat.PrintError("律动 | 当前已暂停，请先用 /kinesis on 开启。");return;}
                if(command.Kit is {} kit)SelectKit(kit,false);
                else if(BoundKit(CurrentGearset)!=null)ApplyEquipment();
                else chat.PrintError("律动 | 当前装备套装没有可用的绑定。");
                return;
            default:chat.PrintError("律动 | 指令或编号无效，请输入 /kinesis help 查看用法。");return;
        }
    }
}
