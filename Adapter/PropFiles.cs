using System.Security.Cryptography;

namespace Kinesis;

// A private directory for this plugin load only. No path from Penumbra,
// the filesystem, or kit data is used as a write or deletion target.
internal sealed class PropFiles:IDisposable
{
    private readonly string folder=Directory.CreateTempSubdirectory("Kinesis-").FullName;
    internal readonly Dictionary<string,string> Map=new(StringComparer.Ordinal);
    private readonly string[] paths;
    private PropFiles(string[] paths){this.paths=paths;}
    internal static PropFiles Create(Performance show)
    {
        var paths=show.HasStaff?StaffArchive.Paths:PropArchive.PathsFor(show);
        var data=show.HasStaff?StaffArchive.Read(show):PropArchive.Read(show);
        var files=new PropFiles(paths);
        try
        {
            for(int i=0;i<paths.Length;i++)
            {
                var path=paths[i];
                var target=Path.Combine(files.folder,Path.GetFileName(path));
                using(var stream=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    files.Map.Add(path,target);
                    stream.Write(data[i]);
                }
                using var check=File.OpenRead(target);
                if(!SHA256.HashData(check).AsSpan().SequenceEqual(SHA256.HashData(data[i])))
                    throw new IOException("Temporary asset read-back failed");
            }
            return files;
        }
        catch{files.Dispose();throw;}
    }
    public void Dispose()
    {
        if(!Directory.Exists(folder))return;
        try
        {
            if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)return;
            foreach(var path in paths)
            {
                var leaf=Path.Combine(folder,Path.GetFileName(path));
                if(Map.TryGetValue(path,out var own) && own==leaf)
                {
                    try{File.Delete(leaf);}
                    catch(IOException){}catch(UnauthorizedAccessException){}
                }
            }
            Directory.Delete(folder,false);
        }
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
