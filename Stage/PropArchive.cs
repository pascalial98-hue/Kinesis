using System.IO.Compression;
using System.Security.Cryptography;

namespace Kinesis;

// Kelubi's mesh names, material links and virtual keys are build constants.
// Nothing in the file, a character, or IPC can name a game replacement path.
internal static class PropArchive
{
    internal const string Root="bgcommon/kinesis/af512f39/";
    internal static readonly string[] Meshes=["can","cup","cap0","cap1","cap2","cap3","cap4","cap5",
        "s58","s59","s60","s61","s62","jelly"];
    internal static readonly string[] Surfaces=["can","op_s58","op_s59","op_s60","op_s61","op_s62","op_jelly"];
    internal static readonly string[] Models=Meshes.Select(n=>Root+"bgparts/"+n+".mdl").ToArray();
    internal static readonly string[] Materials=Surfaces.Select(n=>Root+"material/"+n+".mtrl").ToArray();
    private static readonly string[] Albedo=Surfaces.Select(n=>Root+"texture/"+n+"_d.tex").ToArray();
    private const string Normal=Root+"texture/props_n.tex";
    private static readonly string[] Finish=["can","tools","filling"];
    private static readonly string[] Specular=Finish.Select(n=>Root+"texture/"+n+"_s.tex").ToArray();
    internal static readonly string[] Paths=[..Models,..Materials,..Albedo,Normal,..Specular];
    private const string BladeRoot="bgcommon/kinesis/e4c9a281/";
    internal static readonly string[] DaggerPaths=[BladeRoot+"bgparts/dagger.mdl",BladeRoot+"material/dagger.mtrl",
        BladeRoot+"texture/dagger_d.tex",BladeRoot+"texture/dagger_n.tex",BladeRoot+"texture/dagger_s.tex"];
    internal static string[] PathsFor(Performance show)=>show.Dagger!=null?DaggerPaths:Paths;
    internal static int Surface(int mesh)=>Math.Max(0,mesh-7);
    internal static string[] Maps(int surface)=>
        [Albedo[surface],Normal,Specular[surface switch{0=>0,6=>2,_=>1}]];
    internal static string[] Dependencies(int[] meshes)
    {
        var materials=meshes.Select(Surface).Distinct().ToArray();
        return [..meshes.Select(i=>Models[i]),..materials.Select(i=>Materials[i]),
            ..materials.SelectMany(Maps).Distinct(StringComparer.Ordinal)];
    }
    private const string Digest="84A4ACCB8C9192025F044594104D4CE94A7B0C5580CF67D8F449B1B294AA8835";
    private static void Check(bool value)
    {
        if(!value)throw new InvalidDataException("Invalid idle scene payload");
    }
    internal static void Validate(Performance show)
    {
        if(show.Dagger!=null)
        {
            Check(show.Models is [{Name:"dagger",Texture:0}] &&
                show.Textures[0] is {Name:"dagger",Format:Blocks.Raw,Width:1024,Height:1024,Channels:4});
            return;
        }
        Check(!show.HasStaff && show.Models.Length==Meshes.Length);
        for(int i=0;i<Meshes.Length;i++)
        {
            var model=show.Models[i];
            var skin=show.Textures[model.Texture];
            int side=Surface(i)==0?1024:512;
            Check(model.Name==Meshes[i] && skin.Name==Surfaces[Surface(i)] && skin.Format==Blocks.Raw &&
                skin.Width==side && skin.Height==side && skin.Channels==4 && skin.Pixels.Length==4*side*side);
        }
    }
    internal static byte[][] Read(Performance show)
    {
        using var raw=(show.Dagger!=null?Catalog.Rossi:Catalog.First).Open("Scene.gz");
        return Decode(show,raw);
    }
    internal static byte[][] Decode(Performance show,Stream raw)
    {
        Validate(show);
        bool dagger=show.Dagger!=null;
        string expected=dagger?"32FC3B3DEB9947B794E8BF1243DDD29C53EC88C230FA839F0C0D108F39DE4AD8":Digest;
        Check(raw.CanSeek && raw.Length is >0 and <2097152 && Convert.ToHexString(SHA256.HashData(raw))==expected);
        raw.Position=0;
        using var buffer=new GZipStream(raw,CompressionMode.Decompress,true);
        using var r=new BinaryReader(buffer);
        Check(r.ReadBytes(4).AsSpan().SequenceEqual("KBG2"u8));
        byte[][] data=new byte[PathsFor(show).Length][];
        int slot=0;
        for(;slot<(dagger?2:Models.Length+Materials.Length);slot++)
        {
            int n=r.ReadInt32();
            Check(n>0 && n<=(slot<show.Models.Length?262144:65535));
            var digest=r.ReadBytes(32);
            var part=r.ReadBytes(n);
            Check(part.Length==n && digest.AsSpan().SequenceEqual(SHA256.HashData(part)));
            data[slot]=part;
        }
        Check(buffer.ReadByte()==-1);
        // Reuse the exact corrected image bytes of the independent renderer.
        // Prepare all mip levels on the file worker, never in the frame loop.
        foreach(var key in dagger?new[]{"dagger"}:Surfaces)
        {
            var skin=show.Textures.Single(t=>t.Name==key);
            data[slot++]=Texture(skin.Width,skin.Pixels,true);
        }
        data[slot++]=Flat(128,128,128); // neutral tangent normal and unoccluded
        if(!dagger)data[slot++]=Flat(195,127,30);  // printed can
        data[slot++]=Flat(205,116,75);  // brushed tools
        if(!dagger)data[slot++]=Flat(181,93,0);    // filling
        Check(slot==data.Length);
        return data;
    }
    private static byte[] Flat(byte r,byte g,byte b)
    {
        var rgba=new byte[16*16*4];
        for(int i=0;i<rgba.Length;i+=4){rgba[i]=r;rgba[i+1]=g;rgba[i+2]=b;rgba[i+3]=255;}
        return Texture(16,rgba,false);
    }
    private static byte[] Texture(int side,byte[] source,bool color)
    {
        // Texture2D A8R8G8B8. Each offset is absolute. The source atlas is
        // opaque RGBA, so no premultiplication or change of UV origin.
        int length=80,levels=0;
        for(int n=side;n>0;n>>=1){length+=n*n*4;levels++;}
        var tex=new byte[length];
        using var w=new BinaryWriter(new MemoryStream(tex));
        w.Write(0x00800000u);w.Write(0x1450u);
        w.Write((ushort)side);w.Write((ushort)side);w.Write((ushort)1);w.Write((byte)levels);w.Write((byte)0);
        w.Write(0);w.Write(1);w.Write(2);
        int offset=80;
        for(int n=side;n>0;n>>=1){w.Write(offset);offset+=4*n*n;}
        for(int i=0;i<source.Length;i+=4)
        {
            tex[80+i]=source[i+2];tex[81+i]=source[i+1];tex[82+i]=source[i];tex[83+i]=source[i+3];
        }
        int start=80;
        for(int n=side;n>1;n>>=1)
        {
            int stride=n*4,write=start+stride*n;
            for(int y=0;y<n;y+=2)
            for(int x=0;x<n;x+=2)
            {
                int origin=start+stride*y+4*x;
                for(int c=0;c<4;c++)
                {
                    int i=origin+c;
                    int a=tex[i],b=tex[i+4],d=tex[i+stride],e=tex[i+stride+4];
                    tex[write++]=color && c<3
                        ? (byte)(MathF.Sqrt((a*a+b*b+d*d+e*e)*.25f)+.5f)
                        : (byte)((a+b+d+e+2)/4);
                }
            }
            start+=stride*n;
        }
        Check(start+4==length);
        return tex;
    }
}
