using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Kinesis;

internal enum PackStep { Check, Unpack, Restore, Verify, Start }
internal readonly record struct PackProgress(PackStep Step,int Percent);

internal sealed class AssetPack : IDisposable
{
    private sealed record Part(int Start,int Length,byte[] Hash);
    private readonly record struct Fix(byte Kind,int At,int X,int Y);
    private readonly Dictionary<string,Part> parts=new(StringComparer.Ordinal);
    private readonly Fix[] fixes;
    private readonly byte[] encodedHash,decodedHash;
    private readonly int size;
    private FileStream? file;
    private static AssetPack? active;
    internal bool Reused {get;private set;}
    internal string CachePath {get;}
    internal int Count=>parts.Count;
    internal static string DefaultRoot=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Kinesis","Assets");
    private static Stream Resource(string name)=>typeof(AssetPack).Assembly.GetManifestResourceStream("Kinesis.Pack."+name)
        ??throw new InvalidDataException("Missing Kinesis asset pack.");
    private static void Check(bool ok)
    {
        if(!ok)throw new InvalidDataException("Invalid Kinesis asset data.");
    }

    internal AssetPack(string root)
    {
        using var input=Resource("idx");
        using var r=new BinaryReader(input);
        Check(r.ReadBytes(4).AsSpan().SequenceEqual("KZ01"u8));
        encodedHash=r.ReadBytes(32);decodedHash=r.ReadBytes(32);
        size=r.ReadInt32();
        int count=r.ReadInt32(),offset=0;
        Check(size is >0 and <=1_073_741_824 && count is >0 and <=4096);
        for(int i=0;i<count;i++)
        {
            string name=r.ReadString();
            int length=r.ReadInt32();
            Check(length>0 && length<=size-offset);
            parts.Add(name,new(offset,length,r.ReadBytes(32)));
            offset+=length;
        }
        int edits=r.ReadInt32();
        Check(offset==size && edits is >=0 and <65536);
        fixes=new Fix[edits];
        int end=0;
        for(int i=0;i<edits;i++)
        {
            var f=fixes[i]=new(r.ReadByte(),r.ReadInt32(),r.ReadInt32(),r.ReadInt32());
            int n=f.Kind==0?checked(4*f.X*f.Y):f.Y;
            Check(f.Kind<=2 && f.At>=end && n>0 && n<=16*1024*1024 && f.At<=size-n && f.Y>0 && f.X>=0 &&
                (f.Kind==0?f.X>0:f.X<=f.At-n && n%4==0));
            end=f.At+n;
        }
        Check(input.ReadByte()==-1);
        CachePath=Path.Combine(root,Convert.ToHexString(decodedHash)+".kca");
    }

    // Keep a single read-only handle for the validated version. Independent
    // readers never share a seek position, including the Penumbra file worker.
    private sealed class Slice(FileStream source,int offset,int length):Stream
    {
        private int cursor;
        public override bool CanRead=>true;
        public override bool CanWrite=>false;
        public override bool CanSeek=>true;
        public override long Length=>length;
        public override long Position {get=>cursor;set=>Seek(value,SeekOrigin.Begin);}
        public override long Seek(long amount,SeekOrigin origin)
        {
            long to=checked(amount+(origin switch {SeekOrigin.Begin=>0,SeekOrigin.Current=>cursor,SeekOrigin.End=>length,_=>throw new ArgumentException()}));
            if(to<0 || to>length)throw new IOException("Asset seek outside entry.");
            return cursor=(int)to;
        }
        public override int Read(Span<byte> buffer)
        {
            int n=Math.Min(length-cursor,buffer.Length);
            if(n==0)return 0;
            int got=RandomAccess.Read(source.SafeFileHandle,buffer[..n],offset+cursor);
            if(got==0)throw new EndOfStreamException();
            cursor+=got;return got;
        }
        public override int Read(byte[] buffer,int start,int count)=>Read(buffer.AsSpan(start,count));
        public override void Flush(){}
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int start,int count)=>throw new NotSupportedException();
    }

    internal static Stream Open(string key)
    {
        var pack=Volatile.Read(ref active);
        if(pack?.file is not {} src || !pack.parts.TryGetValue(key,out var part))
            throw new InvalidDataException("Unavailable asset "+key);
        return new BufferedStream(new Slice(src,part.Start,part.Length),32768);
    }
    internal void Activate()
    {
        if(file==null || Interlocked.CompareExchange(ref active,this,null)!=null)
            throw new InvalidOperationException("Asset cache not ready or already mounted.");
    }
    public void Dispose()
    {
        Interlocked.CompareExchange(ref active,null,this);
        file?.Dispose();file=null;
    }

    private bool TryLoad(CancellationToken token,Action<PackProgress> progress,PackStep step)
    {
        if(!File.Exists(CachePath))return false;
        var saved=new FileStream(CachePath,FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.RandomAccess);
        try
        {
            if(saved.Length!=size)return false;
            using var sum=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var block=new byte[512*1024];
            int done=0;
            while(done<size)
            {
                token.ThrowIfCancellationRequested();
                int n=saved.Read(block);
                if(n<=0)return false;
                sum.AppendData(block,0,n);done+=n;
                progress(new(step,step==PackStep.Check?(int)(8L*done/size):96+(int)(3L*done/size)));
            }
            if(!sum.GetHashAndReset().AsSpan().SequenceEqual(decodedHash))return false;
            file=saved;
            return true;
        }
        finally{if(file!=saved)saved.Dispose();}
    }

    private static void UndoDelta(ReadOnlySpan<byte> data,Span<byte> dest,int frames,int width)
    {
        int stride=frames*width,k=0;
        var words=MemoryMarshal.Cast<byte,uint>(dest);
        for(int j=0;j<width;j++)
        {
            uint v=0;
            for(int i=0,offset=j;i<frames;i++,offset+=width,k++)
            {
                v=unchecked(v+(uint)(data[k]|data[k+stride]<<8|data[k+2*stride]<<16|data[k+3*stride]<<24));
                words[offset]=v;
            }
        }
    }
    private void Restore(FileStream output,CancellationToken token,Action<PackProgress> progress)
    {
        int max=fixes.Where(f=>f.Kind==0).Select(f=>4*f.X*f.Y).DefaultIfEmpty().Max();
        byte[] scratch=new byte[max],buf=new byte[Math.Max(max,fixes.Select(f=>f.Y).DefaultIfEmpty().Max())];
        for(int i=0;i<fixes.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            var f=fixes[i];
            int n=f.Kind==0?4*f.X*f.Y:f.Y;
            output.Position=f.Kind==0?f.At:f.X;
            if(f.Kind==0)
            {
                output.ReadExactly(scratch.AsSpan(0,n));
                UndoDelta(scratch.AsSpan(0,n),buf.AsSpan(0,n),f.X,f.Y);
            }
            else
            {
                output.ReadExactly(buf.AsSpan(0,n));
                if(f.Kind==2)for(int j=0;j<n;j+=4)(buf[j],buf[j+2])=(buf[j+2],buf[j]);
            }
            output.Position=f.At;
            output.Write(buf,0,n);
            progress(new(PackStep.Restore,86+7*(i+1)/fixes.Length));
        }
    }

    internal void Prepare(CancellationToken token,Action<PackProgress> progress)
    {
        token.ThrowIfCancellationRequested();
        if(!LocalPath.Safe(CachePath))throw new IOException("A local asset cache directory is required.");
        if(TryLoad(token,progress,PackStep.Check)){Reused=true;return;}
        string folder=Path.GetDirectoryName(CachePath)!;
        Directory.CreateDirectory(folder);
        string temp=CachePath+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            using(var input=Resource("lz2"))
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
            {
                progress(new(PackStep.Check,8));
                Check(SHA256.HashData(input).AsSpan().SequenceEqual(encodedHash));
                input.Position=0;
                new Lzma2Reader().Expand(input,output,size,token,n=>progress(new(PackStep.Unpack,9+(int)(77L*n/size))));
                Check(output.Length==size);
                Restore(output,token,progress);
                token.ThrowIfCancellationRequested();
                progress(new(PackStep.Verify,94));
                output.Position=0;
                Check(SHA256.HashData(output).AsSpan().SequenceEqual(decodedHash));
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            if(!LocalPath.Safe(CachePath))throw new IOException("Redirected asset cache.");
            // A second client may finish first. Never remove its working file.
            try{File.Move(temp,CachePath,true);}
            catch(IOException) when(File.Exists(CachePath))
            {
                if(TryLoad(token,progress,PackStep.Verify))return;
                throw;
            }
            Check(TryLoad(token,progress,PackStep.Verify));
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
