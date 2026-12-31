using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Kinesis;

// Retargeting is done offline against each native skeleton and face template.
// The assembly stores only literal differences and slices of its own verified
// c0801 archive. No installed file, UI string or IPC result supplies patch data.
internal sealed class IdleStandingTargets
{
    private sealed record Recipe(int Face,byte[] SourceHash,byte[] ResultHash,int Bytes,byte[] Edits)
    {
        internal byte[] Apply(byte[] source,byte[] digest)
        {
            if(!SourceHash.AsSpan().SequenceEqual(digest))throw new InvalidDataException("Standing source mismatch.");
            var output=new byte[Bytes];
            ReadOnlySpan<byte> ops=Edits;
            int cursor=0;
            while(!ops.IsEmpty)
            {
                int size=BinaryPrimitives.ReadInt32LittleEndian(ops);
                ops=ops[4..];
                if(size==0 || size>Bytes-cursor || size<cursor-Bytes)
                    throw new InvalidDataException("Invalid standing slice.");
                if(size>0)
                {
                    int from=BinaryPrimitives.ReadInt32LittleEndian(ops);
                    ops=ops[4..];
                    source.AsSpan(from,size).CopyTo(output.AsSpan(cursor));
                }
                else
                {
                    size=-size;
                    ops[..size].CopyTo(output.AsSpan(cursor));
                    ops=ops[size..];
                }
                cursor+=size;
            }
            if(cursor!=Bytes || !SHA256.HashData(output).AsSpan().SequenceEqual(ResultHash))
                throw new InvalidDataException("Standing output mismatch.");
            return output;
        }
    }
    private readonly Dictionary<string,List<Recipe>> items=new(StringComparer.Ordinal);
    internal int Faces {get;}
    private static string ReadName(BinaryReader reader)=>Encoding.ASCII.GetString(reader.ReadBytes(reader.ReadByte()));

    internal IdleStandingTargets(Idle03Pack pack,int body,byte slot)
    {
        using var stream=AssetPack.Open($"Share.Targets.{pack.Kit.Prefix}{body:D4}.gz");
        using var r=new BinaryReader(stream);
        if(!r.ReadBytes(4).AsSpan().SequenceEqual("KB14"u8) || r.ReadUInt16()!=body || ReadName(r)!=pack.Kit.Prefix)
            throw new InvalidDataException("Standing target mismatch.");
        Faces=r.ReadByte();
        if(Faces is <1 or >4)throw new InvalidDataException("Standing faces.");
        int count=r.ReadByte();
        for(int j=0;j<count;j++)
        {
            string name=ReadName(r);
            int face=r.ReadUInt16(),only=r.ReadByte();
            var source=r.ReadBytes(32);
            var result=r.ReadBytes(32);
            int bytes=r.ReadInt32(),size=r.ReadInt32();
            if(face>9 || bytes is <=0 or >16000000 || size is <=0 or >16000000 ||
               only!=0 && !(body==701 && only==3 && name=="pose03_start.pap"))
                throw new InvalidDataException("Invalid standing recipe.");
            var edits=r.ReadBytes(size);
            if(edits.Length!=size)throw new EndOfStreamException();
            // Male Miqo'te pose 03 also has its own ear animation and second timeline.
            if(name=="pose03_start.pap" && body==701 && (slot==3)!=(only==3))continue;
            if(!items.TryGetValue(name,out var list))items.Add(name,list=[]);
            list.Add(new(face,source,result,bytes,edits));
        }
        if(stream.ReadByte()!=-1)throw new InvalidDataException("Trailing standing data.");
    }

    internal void Emit(string game,byte[] data,byte[] hash,Action<string,byte[],byte[]> save)
    {
        if(!items.Remove(Path.GetFileName(game),out var list))
        {
            if(game.EndsWith(".pap",StringComparison.Ordinal))throw new InvalidDataException("No standing PAP.");
            save(game,data,hash);
            return;
        }
        bool face=game.Contains("/f0002/nonresident/",StringComparison.Ordinal);
        if(list.Count!=(face?Faces:1))throw new InvalidDataException("Standing variants.");
        foreach(var recipe in list)
        {
            if(face!=(recipe.Face!=0))throw new InvalidDataException("Standing template.");
            var path=face?game.Replace("/f0002/",$"/f{recipe.Face:D4}/",StringComparison.Ordinal):game;
            save(path,recipe.Apply(data,hash),recipe.ResultHash);
        }
    }

    internal void Verify()
    {
        if(items.Count!=0)throw new InvalidDataException("Unused standing recipes.");
    }
}
