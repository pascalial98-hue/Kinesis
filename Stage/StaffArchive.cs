using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Kinesis;

// Only these private virtual paths may be registered. There are no filesystem
// paths, collection selectors, settings, or user-supplied keys in the payload.
internal static class StaffArchive
{
    internal const string Root="bgcommon/kinesis/f3071c08/";
    internal const string Model=Root+"bgparts/ferula.mdl";
    internal static readonly string[] Paths=[Model,Root+"material/ferula.mtrl",
        Root+"texture/ferula_d.tex",Root+"texture/ferula_n.tex",Root+"texture/ferula_s.tex"];
    private const string Digest="079A9587863420659BD66F0738812DE79265C27A259574919455D90B13C29EC3";

    internal static byte[][] Read(Performance show)
    {
        if(!show.HasStaff)throw new InvalidOperationException("Staff kit only");
        using var resource=Catalog.Gilberta.Open("Scene.gz");
        return Decode(show.Textures[0],resource);
    }
    internal static byte[][] Decode(Skin skin,Stream raw)
    {
        void Check(bool valid)
        {
            if(!valid)throw new InvalidDataException("Damaged staff resource");
        }
        Check(raw.CanSeek && raw.Length is >0 and <16777216 && skin is {Width:2048,Height:2048,Format:Blocks.Srgb} &&
            skin.Pixels.Length==5592432 && Convert.ToHexString(SHA256.HashData(raw))==Digest);
        raw.Position=0;
        using var buffer=new GZipStream(raw,CompressionMode.Decompress,true);
        using var r=new BinaryReader(buffer);
        Check(r.ReadBytes(4).AsSpan().SequenceEqual("KBG1"u8) &&
            r.ReadBytes(32).AsSpan().SequenceEqual(SHA256.HashData(skin.Pixels)));
        byte[] Part(int limit)
        {
            int length=r.ReadInt32();
            Check(length>0 && length<=limit);
            var digest=r.ReadBytes(32);var data=r.ReadBytes(length);
            Check(data.Length==length && digest.AsSpan().SequenceEqual(SHA256.HashData(data)));
            return data;
        }
        byte[] Tex(byte[] blocks)
        {
            Check(blocks.Length==skin.Pixels.Length);
            byte[] tex=new byte[80+blocks.Length];
            using var w=new BinaryWriter(new MemoryStream(tex));
            w.Write(0x00800000u);w.Write(0x6432u); // Texture2D, BC7
            w.Write((ushort)skin.Width);w.Write((ushort)skin.Height);
            w.Write((ushort)1);w.Write((byte)skin.Levels);w.Write((byte)0);
            w.Write(0);w.Write(1);w.Write(2);
            int offset=80;
            for(int i=0;i<skin.Levels;i++){w.Write(offset);offset+=skin.Bytes(i);}
            Check(offset==tex.Length);
            blocks.CopyTo(tex,80);
            return tex;
        }
        byte[] model=Part(1048576),material=Part(65535),patch=Part(1048576);
        Check(patch.Length%20==0);
        var albedo=Tex(skin.Pixels);
        int previous=-16;
        for(int i=0;i<patch.Length;i+=20)
        {
            int start=BinaryPrimitives.ReadInt32LittleEndian(patch.AsSpan(i,4));
            Check(start>=previous+16 && start%16==0 && start<=skin.Pixels.Length-16);
            patch.AsSpan(i+4,16).CopyTo(albedo.AsSpan(start+80));
            previous=start;
        }
        var result=new[]{model,material,albedo,Tex(Part(skin.Pixels.Length)),Tex(Part(skin.Pixels.Length))};
        Check(r.BaseStream.ReadByte()==-1);
        return result;
    }
}
