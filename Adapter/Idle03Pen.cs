using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace Kinesis;

// All IPC calls are made by the framework update or plugin disposal. Only
// register a collection-bound temporary mod. No dependency on LL internals.
internal sealed class Idle03Pen(IDalamudPluginInterface pi,IPluginLog log):ISharePen
{
    private const string Tag="Kinesis.Kelubi.Idle03.Preview";
    private const int Priority=-10;
    public ShareTarget Lookup()
    {
        bool pen=false,ll=false;
        foreach(var plugin in pi.InstalledPlugins)
        {
            if(!plugin.IsLoaded)continue;
            if(plugin.InternalName=="Penumbra")pen=true;
            if(plugin.InternalName=="LightlessSync")ll=true;
        }
        if(!pen || !ll)return new(default,"",!pen?"需 Penumbra":"需 Lightless");
        var player=pi.GetIpcSubscriber<int,(bool Valid,bool Individual,(Guid Id,string Name) Effective)>(
            "Penumbra.GetCollectionForObject.V5").InvokeFunc(0);
        if(!player.Valid || player.Effective.Id==Guid.Empty)return new(default,"","等待合集");
        var lookup=pi.GetIpcSubscriber<byte,(Guid Id,string Name)?>("Penumbra.GetCollection");
        if(player.Effective.Id==lookup.InvokeFunc(224)?.Id ||
            !player.Individual && player.Effective.Id!=lookup.InvokeFunc(0)?.Id)
            return new(default,"","需个人合集");
        string root=pi.GetIpcSubscriber<string>("Penumbra.GetModDirectory").InvokeFunc();
        if(string.IsNullOrWhiteSpace(root))return new(default,"","等待目录");
        return new(player.Effective.Id,root);
    }
    public string[] Resolve(string[] paths)=>
        pi.GetIpcSubscriber<string[],string[],(string[],string[][])>("Penumbra.ResolvePlayerPaths")
            .InvokeFunc(paths,Array.Empty<string>()).Item1;
    public int Register(Guid id,Dictionary<string,string> files)=>
        pi.GetIpcSubscriber<string,Guid,Dictionary<string,string>,string,int,int>("Penumbra.AddTemporaryMod.V5")
            .InvokeFunc(Tag,id,new(files,StringComparer.Ordinal),"",Priority);
    public int Remove(Guid id)=>
        pi.GetIpcSubscriber<string,Guid,int,int>("Penumbra.RemoveTemporaryMod.V5").InvokeFunc(Tag,id,Priority);
    public void Note(string text)=>log.Information("Kinesis LL03 | "+text);
}
