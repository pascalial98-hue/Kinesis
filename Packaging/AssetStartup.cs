namespace Kinesis;

// Work on immutable kit data only. The host creates all game-facing services
// on the framework thread after the complete bank is ready.
internal sealed class AssetStartup : IDisposable
{
    private readonly CancellationTokenSource stop=new();
    private readonly Task<(AssetPack Pack,KitPicker Kits)> worker;
    private int meter;
    private bool disposed;
    internal PackProgress Progress
    {
        get{int v=Volatile.Read(ref meter);return new((PackStep)(v>>8),v&255);}
    }
    internal bool Done=>worker.IsCompleted;
    internal (AssetPack Pack,KitPicker Kits) Result=>worker.GetAwaiter().GetResult();

    internal AssetStartup(MotionKit kit,string? directory=null)
    {
        var token=stop.Token;
        void Report(PackProgress p)=>Volatile.Write(ref meter,((int)p.Step<<8)|p.Percent);
        worker=Task.Run(()=>
        {
            var pack=new AssetPack(directory??AssetPack.DefaultRoot);
            try
            {
                pack.Prepare(token,Report);
                token.ThrowIfCancellationRequested();
                pack.Activate();
                Report(new(PackStep.Start,99));
                var kits=new KitPicker(kit);
                token.ThrowIfCancellationRequested();
                Report(new(PackStep.Start,100));
                return (pack,kits);
            }
            catch{pack.Dispose();throw;}
        },token);
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        stop.Cancel();
        // Never wait on a decompressor during hot unload. Also observe faults
        // if unloading raced the worker before the framework saw its result.
        _=worker.ContinueWith(t=>{
            if(t.IsCompletedSuccessfully)t.Result.Pack.Dispose();
            else _=t.Exception;
            stop.Dispose();
        },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
    }
}
