using System.Globalization;

namespace Kinesis;

// Numbers in preferences and commands match the game's one-based equipment list.
internal static class Gearsets
{
    internal const int Max=100;
    internal static int Number(int index,int id,bool exists)=>
        exists && (uint)index<Max && index==id ? index+1 : 0;

    internal static MotionKit? Lookup(string? key)
    {
        if(int.TryParse(key,NumberStyles.None,CultureInfo.InvariantCulture,out int n))
            return n>=1 && n<=Catalog.Kits.Count?Catalog.Kits[n-1]:null;
        foreach(var kit in Catalog.Kits)
            if(key==kit.Title || string.Equals(Catalog.CurrentId(key),kit.Id,StringComparison.OrdinalIgnoreCase))return kit;
        return null;
    }

}

// React to a confirmed equipment change once. A manual choice remains in
// effect until another number is equipped, including across zone changes.
internal sealed class GearsetWatch
{
    internal ulong Owner {get;private set;}
    internal int Number {get;private set;}
    private int candidate,handled;
    private long since;
    private bool manual;
    internal void Manual()
    {
        if(candidate!=0)handled=candidate;
        else manual=true;
    }
    internal void Reset()
    {
        Owner=0;Number=candidate=handled=0;manual=false;
    }
    internal bool Observe(ulong owner,int n,long now,bool enabled)
    {
        if(Owner!=owner)
        {
            Owner=owner;Number=candidate=handled=0;
        }
        if(!enabled){handled=0;manual=false;}
        if(owner==0 || n is <1 or >Gearsets.Max){Number=candidate=0;return false;}
        if(manual){handled=n;manual=false;}
        if(candidate!=n)
        {
            candidate=n;since=now;Number=0;
            return false;
        }
        if(now-since<80)return false;
        Number=n;
        if(!enabled || handled==n)return false;
        handled=n;
        return true;
    }
}

internal enum KitAction { Invalid, Panel, On, Off, Select, Bind, Unbind, Auto, Help }
internal readonly record struct KitCommand(KitAction Action,MotionKit? Kit=null,string? Numbers=null)
{
    internal static KitCommand Parse(string args)
    {
        var a=args.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(a.Length==0)return new(KitAction.Panel);
        string first=a[0].ToLowerInvariant();
        if(a.Length==1)
        {
            return first switch
            {
                "on"=>new(KitAction.On),"off"=>new(KitAction.Off),
                "auto"=>new(KitAction.Auto),"help"=>new(KitAction.Help),
                _=>Gearsets.Lookup(first) is {} value?new(KitAction.Select,value):default
            };
        }
        if(a.Length==2 && first=="kit" && Gearsets.Lookup(a[1]) is {} kit)return new(KitAction.Select,kit);
        if(first is not ("bind" or "unbind") || GearsetRules.Parse(a[1]) is not {} ids)return default;
        if(a.Length==2 && first=="unbind")return new(KitAction.Unbind,null,GearsetRules.Format(ids));
        if(a.Length==3 && first=="bind" && Gearsets.Lookup(a[2]) is {} dest)
            return new(KitAction.Bind,dest,GearsetRules.Format(ids));
        return default;
    }
}
