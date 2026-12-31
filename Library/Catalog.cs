using System.Reflection;
namespace Kinesis;

// A kit is a complete pair of motion and performance banks. Resolve only
// keys listed by the build, never a path supplied by the user's settings.
internal enum RestStyle { Paw, Repose }
internal sealed record MotionKit(string Id,string Title,string Prefix,bool Staff=false,
    bool HostTail=false,RestStyle Rest=RestStyle.Paw,bool FittedShoulders=false,int IdleJumpFrames=85,bool Thunder=false,bool Rossi=false)
{
    internal bool HasAerial=>Staff || Thunder;
    internal Stream Open(string leaf)
    {
        if(leaf.IndexOfAny(['/','\\',':'])>=0 || leaf.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("Invalid resource",nameof(leaf));
        if(leaf.EndsWith(".gz",StringComparison.Ordinal))return AssetPack.Open(Prefix+"."+leaf);
        return typeof(MotionKit).Assembly.GetManifestResourceStream($"Kinesis.Assets.{Prefix}.{leaf}")
            ?? throw new InvalidDataException($"Missing resource {Id}/{leaf}");
    }
}

internal static class Catalog
{
    internal const string LegacyId="sweetpie", DefaultId="kelubi";
    internal static readonly MotionKit First=new(DefaultId,"小刻","Kelubi");
    internal const string GilbertaId="gilberta";
    internal static readonly MotionKit Gilberta=new(GilbertaId,"洁尔佩塔","Gilberta",
        Staff:true,HostTail:true,Rest:RestStyle.Repose,FittedShoulders:true,IdleJumpFrames:87);
    internal const string ZhuangId="zhuangfangyi";
    internal static readonly MotionKit Zhuang=new(ZhuangId,"庄方宜","ZhuangFangyi",
        HostTail:true,Rest:RestStyle.Repose,FittedShoulders:true,Thunder:true);
    internal const string RossiId="rossi";
    internal static readonly MotionKit Rossi=new(RossiId,"洛茜","Rossi",
        HostTail:true,Rest:RestStyle.Repose,FittedShoulders:true,Rossi:true);
    internal static readonly IReadOnlyList<MotionKit> Kits=Array.AsReadOnly<MotionKit>([First,Gilberta,Zhuang,Rossi]);
    internal static string? CurrentId(string? id)=>string.Equals(id,LegacyId,StringComparison.OrdinalIgnoreCase)?First.Id:id;
    internal static MotionKit Resolve(string? id) =>
        Kits.FirstOrDefault(k=>string.Equals(k.Id,CurrentId(id),StringComparison.OrdinalIgnoreCase))??First;
}
