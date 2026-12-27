using System.Globalization;

namespace Kinesis;

[Serializable]
public sealed class GearsetRule
{
    public string Kit {get;set;}="";
    public int[] Numbers {get;set;}=[];
    internal string Text=>GearsetRules.Format(Numbers);
}

internal static class GearsetRules
{
    // The editable form accepts both IME punctuation and plain ASCII.
    internal static int[]? Parse(string? input)
    {
        if(string.IsNullOrWhiteSpace(input) || input.Length>512)return null;
        var text=input.Replace('，',',').Replace('、',',').Replace('；',',').Replace(';',',')
            .Replace('－','-').Replace('–','-').Replace('—','-').Replace('~','-').Replace('～','-');
        for(int d=0;d<=9;d++)text=text.Replace((char)('０'+d),(char)('0'+d));
        var values=new SortedSet<int>();
        static bool Valid(string part,out int n)=>int.TryParse(part.Trim(),NumberStyles.None,
            CultureInfo.InvariantCulture,out n) && n is >=1 and <=Gearsets.Max;
        foreach(var part in text.Split(','))
        {
            var range=part.Split('-');
            if(range.Length>2 || !Valid(range[0],out int start) || !Valid(range[^1],out int end) || start>end)
                return null;
            for(int n=start;n<=end;n++)values.Add(n);
        }
        return values.ToArray();
    }
    internal static string Format(int[] numbers)
    {
        var result=new List<string>();
        for(int i=0;i<numbers.Length;i++)
        {
            int a=numbers[i];
            while(i+1<numbers.Length && numbers[i+1]==numbers[i]+1)i++;
            int b=numbers[i];
            result.Add(a==b?$"{a}":a+1==b?$"{a},{b}":$"{a}-{b}");
        }
        return string.Join(",",result);
    }
    internal static int Conflict(IReadOnlyList<GearsetRule> rules,int editing,string text)
    {
        if(editing< -1 || editing>=rules.Count || Parse(text) is not {} numbers)return -1;
        for(int i=0;i<rules.Count;i++)
        {
            if(i==editing)continue;
            foreach(int n in rules[i].Numbers)
                if(Array.BinarySearch(numbers,n)>=0)return n;
        }
        return 0;
    }
    internal static bool Save(List<GearsetRule> rules,int editing,string text,string kitId)
    {
        if(Gearsets.Lookup(kitId) is not {} kit || Conflict(rules,editing,text)!=0)return false;
        var rule=new GearsetRule{Numbers=Parse(text)!,Kit=kit.Id};
        if(editing<0)rules.Add(rule);
        else rules[editing]=rule;
        return true;
    }
    internal static bool Delete(List<GearsetRule> rules,int editing)
    {
        if((uint)editing>=(uint)rules.Count)return false;
        rules.RemoveAt(editing);return true;
    }
    internal static bool Exclude(List<GearsetRule> rules,string text)
    {
        if(Parse(text) is not {} remove)return false;
        bool changed=false;
        for(int i=rules.Count-1;i>=0;i--)
        {
            var kept=rules[i].Numbers.Except(remove).ToArray();
            if(kept.Length==rules[i].Numbers.Length)continue;
            if(kept.Length==0)rules.RemoveAt(i);
            else rules[i].Numbers=kept;
            changed=true;
        }
        return changed;
    }
    internal static string? KitFor(IReadOnlyList<GearsetRule> rules,int number)
    {
        if(number is <1 or >Gearsets.Max)return null;
        for(int i=0;i<rules.Count;i++)
            if(Array.BinarySearch(rules[i].Numbers,number)>=0)return rules[i].Kit;
        return null;
    }
    internal static void Normalize(Dictionary<ulong,List<GearsetRule>> all)
    {
        foreach(var owner in all.Keys.ToArray())
        {
            var rules=all[owner];
            if(owner==0 || rules==null){all.Remove(owner);continue;}
            var used=new HashSet<int>();
            rules.RemoveAll(rule=>{
                if(rule?.Numbers==null || Gearsets.Lookup(rule.Kit) is not {} kit)return true;
                rule.Kit=kit.Id;
                rule.Numbers=rule.Numbers.Where(n=>n is >=1 and <=Gearsets.Max && used.Add(n)).Order().ToArray();
                return rule.Numbers.Length==0;
            });
            if(rules.Count==0)all.Remove(owner);
        }
    }
}
