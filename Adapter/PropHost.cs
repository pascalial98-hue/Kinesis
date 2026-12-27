using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace Kinesis;

// The only client object this class accepts is the return value of Create.
// It has no actor, equipment, movement, timeline or object-table access.
internal sealed unsafe class PropHost(IDalamudPluginInterface pi,IPluginLog log,Performance show):IPropHost,IDisposable
{
    private const int Priority=1;
    private readonly string tag=(show.HasStaff?"Kinesis.Staff.":"Kinesis.Props.")+Guid.NewGuid().ToString("N");
    private Task<PropFiles>? pending;
    private sealed class Slot
    {
        internal BgObject* Item;
        internal bool Drawn,Checked;
        internal float Alpha=1;
    }
    private readonly Slot[] slots=Enumerable.Range(0,show.Models.Length).Select(_=>new Slot()).ToArray();
    private PropBatch? owner;
    private PropMount? lateMount;
    private int live;
    private int notes=18;
    private int waitingPart,waitingState;
    public void Note(string message)
    {
        if(notes>0){notes--;log.Information((show.HasStaff?"Kinesis staff ":"Kinesis props ")+message);}
    }
    private static bool Loaded(IExposedPlugin p)=>p.IsLoaded && p.InternalName=="Penumbra";
    public Guid Collection()
    {
        if(BgObject.Addresses.Create.Value==0 ||
           !pi.InstalledPlugins.Any(Loaded))return Guid.Empty;
        // Independent BG models use the default paths, not the player's
        // character collection. ApiCollectionType.Default is 224.
        return pi.GetIpcSubscriber<byte,(Guid Id,string Name)?>("Penumbra.GetCollection").InvokeFunc(224)?.Id??Guid.Empty;
    }
    public Dictionary<string,string>? Prepare()
    {
        pending??=Task.Run(()=>PropFiles.Create(show));
        if(!pending.IsCompleted)return null;
        try{return pending.GetAwaiter().GetResult().Map;}
        catch{pending=null;throw;}
    }
    public string Resolve(string path)=>
        pi.GetIpcSubscriber<string,string>("Penumbra.ResolveDefaultPath").InvokeFunc(path);
    public bool Register(Guid id,Dictionary<string,string> files)
    {
        // Keep the original map private. Only this tag can be removed.
        var result=pi.GetIpcSubscriber<string,Guid,Dictionary<string,string>,string,int,int>(
            "Penumbra.AddTemporaryMod.V5").InvokeFunc(tag,id,new(files,StringComparer.Ordinal),"",Priority);
        if(result is 0 or 1)return true;
        Note($"temporary registration code={result}");return false;
    }
    public bool Remove(Guid id)
    {
        var result=pi.GetIpcSubscriber<string,Guid,int,int>(
            "Penumbra.RemoveTemporaryMod.V5").InvokeFunc(tag,id,Priority);
        // Absent collection or absent mod also means there is no lease.
        if(result is 0 or 1 or 2 or 3)return true;
        Note($"temporary removal code={result}");return false;
    }
    public bool Spawn(PropBatch batch)
    {
        if(owner!=null || live!=0 || batch.Models.Length>slots.Length || BgObject.Addresses.Create.Value==0)return false;
        waitingPart=waitingState=0;
        owner=batch;
        return true;
    }
    private bool LoadNext(PropBatch batch)
    {
        // Spread creation across the hidden lead-in. A direct GPose entry
        // inside an existing action has no lead-in and loads immediately.
        int limit=batch.Models.Length;
        if(limit-live>2 && !Array.Exists(batch.Poses,static p=>p.Opacity>0))limit=live+2;
        for(int i=live;i<limit;i++)
        {
            var slot=slots[i];
            var item=BgObject.Create(batch.Models[i],string.Empty);
            if(item==null)return false;
            slot.Item=item;live++;
            slot.Drawn=slot.Checked=false;slot.Alpha=1;
            item->IsVisible=false;
            Move(item,batch.Poses[i]);
        }
        return true;
    }
    private static void Move(BgObject* item,in PropMount mount)
    {
        item->Position=mount.Position;
        item->Rotation=mount.Rotation;
        item->Scale=mount.Scale;
    }
    private static void Refresh(BgObject* item,bool staff)
    {
        if(staff)item->IsTransformChanged=true;
        item->UpdateCulling();
        item->UpdateTransforms(false);
    }
    public bool FollowStaff(PropBatch batch,in PropMount mount)
    {
        // No IPC, load, lifetime or visibility changes in the animation pass.
        if(!show.HasStaff || batch!=owner || live!=1 || !slots[0].Drawn ||
            slots[0].Item==null || !(mount.Opacity>.002f))return false;
        var item=slots[0].Item;
        Move(item,mount);
        Refresh(item,true);
        lateMount=mount;
        return true;
    }
    private PropLoad Waiting(int part,int value)
    {
        waitingPart=part;waitingState=value;
        return PropLoad.Waiting;
    }
    private PropLoad Inspect(BgObject* item)
    {
        if(item==null)return PropLoad.Failed;
        var mdl=item->ModelResourceHandle;
        if(mdl==null || mdl->LoadState!=7 || mdl->ModelData==null ||
           mdl->MaterialResourceHandles==null)return Waiting(1,mdl==null?-1:mdl->LoadState);
        var mat=mdl->MaterialResourceHandles[0];
        if(mat==null || mat->LoadState!=7 || mat->Material==null || mat->Textures==null)
            return Waiting(2,mat==null?-1:mat->LoadState);
        if(mat->TextureCount!=3){Note($"material texture count={mat->TextureCount}");return PropLoad.Failed;}
        for(int i=0;i<3;i++)
        {
            var tex=mat->Textures[i].TextureResourceHandle;
            if(tex==null || tex->LoadState!=7)return Waiting(3+i,tex==null?-1:tex->LoadState);
        }
        return PropLoad.Ready;
    }
    public PropLoad Place(PropBatch batch)
    {
        if(batch!=owner || live>batch.Poses.Length)return PropLoad.Failed;
        if(live<batch.Poses.Length)
        {
            if(!LoadNext(batch))return PropLoad.Failed;
            if(live<batch.Poses.Length)return PropLoad.Waiting;
        }
        // Validate the entire set before showing a single piece. A missing
        // lid or material hands the whole scene back to the GPU in one tick.
        for(int i=0;i<live;i++)
        {
            var state=Inspect(slots[i].Item);
            if(state!=PropLoad.Ready)return state;
        }
        waitingPart=0;
        for(int i=0;i<live;i++)
        {
            var slot=slots[i];var item=slot.Item;
            ref readonly var mount=ref batch.Poses[i];
            bool visible=mount.Opacity>0;
            // On the next Update the measured pose is normally the one
            // already applied after animation. Still advance opacity.
            bool current=lateMount is {} last && last==mount;
            lateMount=null;
            if(visible && !current)Move(item,mount);
            bool changed=!slot.Checked || slot.Drawn!=visible;
            if(changed)
            {
                item->IsVisible=visible;slot.Drawn=visible;slot.Checked=true;
            }
            if(!visible)continue;
            if(mount.Opacity!=slot.Alpha || changed && slot.Alpha!=1)
            {
                item->SetTransparency(1-mount.Opacity);
                slot.Alpha=mount.Opacity;
            }
            if(!current)Refresh(item,show.HasStaff);
        }
        return PropLoad.Ready;
    }
    public void Destroy()
    {
        owner=null;lateMount=null;
        // Also covers a partial Spawn. Work backwards while the temporary
        // mapping is still owned. No lookup of another actor or equipment.
        while(live>0)
        {
            var slot=slots[--live];
            var old=slot.Item;slot.Item=null;
            if(old==null)continue;
            try
            {
                old->IsVisible=false;
                old->CleanupRender();
                old->Dtor(1);
            }
            catch(Exception e){Note("scene object release "+e.GetType().Name);}
        }
        if(waitingPart>0)
        {
            string part=waitingPart switch{1=>"model",2=>"material",3=>"albedo",4=>"normal",_=>"specular"};
            Note($"scene closed waiting for {part}, state={waitingState}.");
            waitingPart=0;
        }
    }
    public void Dispose()
    {
        Destroy();
        if(pending is {} task)
        {
            pending=null;
            if(task.IsCompletedSuccessfully)task.Result.Dispose();
            else _=task.ContinueWith(t=>{
                if(t.IsCompletedSuccessfully)t.Result.Dispose();else _=t.Exception;
            },TaskScheduler.Default);
        }
    }
}
