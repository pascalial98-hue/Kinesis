using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace Kinesis;

// animation binding, never infer the playing clip from the PAP name alone.
internal static unsafe class GamePhase
{
    internal static Bindings Observe(CharacterBase* model,int body,bool ownStanding=false)
    {
        var set = new Bindings();
        var sk = model->Skeleton;
        if (sk == null || sk->PartialSkeletonCount is 0 or > 64 || sk->PartialSkeletons == null) return default;
        ref var controls=ref sk->PartialSkeletons[0].AnimationControllersFixed;
        if(controls.Count>256) return default;

        foreach(var item in controls)
        {
            var ctrl=item.Value;
            if(ctrl==null || ctrl->HavokAnimationControl==null) continue;
            var pack=ctrl->PapResourceHandle;
            if(pack==null || pack->AnimationsPtr==null || pack->AnimationCount is 0 or > 32) continue;
            var h=ctrl->HavokAnimationControl;
            var b=h->Binding.ptr;
            var container=pack->HavokAnimationContainer;
            if(b==null || b->Animation.ptr==null || container==null || container->Bindings.Data==null ||
               container->Bindings.Length is < 1 or > 128) continue;
            if (!(h->Weight >= 0 && float.IsFinite(h->Weight))) continue;
            for(int j=0;j<pack->AnimationCount;j++)
            {
                var a=pack->AnimationsPtr+j;
                int index=a->HavokIndex;
                if(index<0 || index>=container->Bindings.Length || container->Bindings[index].ptr!=b) continue;
                set.Add(a->Name,h->LocalTime,b->Animation.ptr->Duration,h->Weight,ownStanding,body);
                if(set.Blocked) return set;
                break;
            }
        }
        return set;
    }
}
