namespace Kinesis;

// Optional local logging and PAP matching must not resolve UNC shares,
// redirected paths or directory links. Check parents from the volume down.
internal static class LocalPath
{
    internal static bool Safe(string path)
    {
        try {return Check(path);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        { return false; }
    }
    private static bool Check(string path)
    {
        if(string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.Length<3 || !char.IsAsciiLetter(path[0]) || path[1]!=':' ||
            (path[2]!='\\' && path[2]!='/') || path.IndexOf(':',2)>=0)return false;
        var root=Path.GetPathRoot(path);
        if(root==null || root.Length!=3 || new DriveInfo(root).DriveType!=DriveType.Fixed)return false;
        foreach(var part in Path.GetRelativePath(root,Path.GetFullPath(path)).Split(Path.DirectorySeparatorChar))
        {
            root=Path.Combine(root,part);
            if(Path.Exists(root) && (File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)return false;
        }
        return true;
    }
}
