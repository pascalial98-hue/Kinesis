using System.Diagnostics;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;

namespace Kinesis;

// Same actor-level event used by the local footfall recorder. Do not attach
// to the general mixer or inspect any actor through a retained pointer.
internal sealed class RideFootsteps : IDisposable
{
    private delegate void FootEvent(nint actor,int id,int variant);
    private const string Selector="E9 ?? ?? ?? ?? 49 8B CE E8 ?? ?? ?? ?? 8B F8";
    private Hook<FootEvent>? hook;
    private bool tried;
    private volatile int thread;
    private GlideSteps permission;
    private int muted,unknown,session;

    internal void Prepare(IGameInteropProvider interop,ISigScanner scanner,IPluginLog log)
    {
        if(tried)return;
        tried=true;
        try
        {
            if(!scanner.TryScanText(Selector,out var address) || address==0)
                throw new InvalidOperationException("Missing actor footstep event");
            hook=interop.HookFromAddress<FootEvent>(address,OnStep);
            hook.Enable();
            thread=Environment.CurrentManagedThreadId;
            log.Information("Kinesis local ride footstep filter ready.");
        }
        catch(Exception e)
        {
            thread=0;
            log.Warning(e,"Kinesis left the original footsteps enabled.");
        }
    }
    internal void Clear()=>permission=default;
    internal void Update(nint actor,in AnimationFrame frame,in StagePose evaluated,IPluginLog log)
    {
        int current=Environment.CurrentManagedThreadId;
        if(current!=thread){Clear();return;}
        if(session!=0 && (!frame.Aerial.Active || session!=frame.Aerial.Serial))
        {
            log.Information($"Kinesis ride {session}: suppressed {muted} local footfalls, passed {unknown} unfamiliar events.");
            session=muted=unknown=0;
        }
        permission=GlideSteps.Observe(actor,current,Stopwatch.GetTimestamp(),Stopwatch.Frequency*95/1000,frame,evaluated);
        if(permission.Actor!=0)session=frame.Aerial.Serial;
    }

    private void OnStep(nint actor,int id,int variant)
    {
        int current=Environment.CurrentManagedThreadId;
        if(current==thread && permission.Actor==actor && actor!=0)
        {
            long now=Stopwatch.GetTimestamp();
            if(permission.Skip(actor,current,now,id,variant)){muted++;return;}
            if(now>=permission.Stamp && now<permission.Deadline)unknown++;
        }
        // Calls for other actors can be in flight as the user switches kits.
        // The disposed hook can still route them to the unmodified entry.
        hook!.OriginalDisposeSafe(actor,id,variant);
    }
    public void Dispose()
    {
        if(!tried)return;
        thread=0;Clear();
        hook?.Dispose();
        tried=false;session=muted=unknown=0;
    }
}
