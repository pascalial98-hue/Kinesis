using System.Diagnostics;
using System.Text;

namespace Kinesis;

// Keep only a small, immutable report. Don't keep the exception or serialize
// messages, player data, equipment lists, full stack strings or file paths.
internal sealed record KitIssue(string Code,string Summary,string Advice,string Report)
{
    internal static KitIssue Create(string code,Exception? error,Version? host,
        MotionKit active,MotionKit? requested,bool automatic,bool gearValid,
        long elapsed,string worker,string step,Node node,Gait gait,Version? structures=null,string? layout=null)
    {
        var (summary,advice)=code switch
        {
            "K01"=>("动作更新异常，已暂停","请先复制诊断信息，再到卫月插件管理器停用并重新启用 Kinesis。"),
            "K02"=>("套装切换失败，保留原套装","可重新选择套装。若再次失败，请复制诊断信息反馈。"),
            "K03"=>("无法读取装备列表，自动切换已暂停","仍可手动选择套装。请在卫月重新加载插件以恢复联动。"),
            "K04"=>("套装准备超时，已取消切换","请稍后重试。若再次超时，请复制诊断信息，再到卫月重新加载插件。"),
            "K05"=>("未能确认装备编号，已取消自动切换","请在切图或拍照结束后手动选择套装，或输入 /kinesis auto。"),
            "K06"=>("卫月组件与动作接口不匹配，已暂停","请复制诊断信息反馈，并检查卫月和 Kinesis 是否有可用更新。"),
            "K07"=>("动作资源准备失败","请检查本地磁盘空间和写入权限，再重试。"),
            _=>throw new ArgumentOutOfRangeException(nameof(code))
        };
        var text=new StringBuilder(512);
        text.AppendLine($"Kinesis {typeof(KitIssue).Assembly.GetName().Version} | {code} {summary}");
        text.AppendLine(FormattableString.Invariant($"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} | Dalamud {host} | .NET {Environment.Version}"));
        text.AppendLine($"ClientStructs={structures} controllers={layout}");
        text.AppendLine($"active={active.Id} target={requested?.Id??"-"} source={(requested==null?"-":automatic?"gearset":"manual")} gearReady={gearValid}");
        text.AppendLine($"stage={step} worker={worker} elapsedMs={elapsed} motion={node}/{gait}");
        for(int n=0;error!=null && n<4;n++,error=error.InnerException)
        {
            text.AppendLine($"{error.GetType().Name} 0x{error.HResult:X8}");
            try
            {
                int count=0;
                foreach(var frame in new StackTrace(error,false).GetFrames())
                {
                    var method=frame.GetMethod();
                    if(method?.DeclaringType is not {} type || type.Assembly!=typeof(KitIssue).Assembly)continue;
                    text.AppendLine($"  {type.Name}.{method.Name} +{frame.GetILOffset()}");
                    if(++count==8)break;
                }
            }
            catch(Exception){text.AppendLine("  stack unavailable");}
        }
        return new(code,summary,advice,text.ToString().TrimEnd());
    }
}
