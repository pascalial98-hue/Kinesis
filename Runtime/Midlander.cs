using System.Numerics;

namespace Kinesis;

// Base heights measured from n_hara in the retail b0001 reference poses.
// Authoring-space filters (including foot contact) keep their original units.
// Only a supported body and a verified parent map qualify for submission.
internal static class Midlander
{
    internal const int Reference=801;
    internal const float SourceHeight=.998853f;
    internal static float Ratio(int body)=>body switch
    {
        Reference or 1401=>1f,
        201 or 401 or 1801=>1.0366f/SourceHeight,
        101 or 301 or 701 or 1301 or 1701=>1.07677f/SourceHeight,
        501=>1.225f/SourceHeight,
        601 or 1001 or 1601=>1.219554f/SourceHeight,
        _=>0
    };
    internal static bool Supports(int body)=>Ratio(body)>0;
    internal static int Frames(int body,Gait gait,bool lead=false,bool side=false)
    {
        if(!Supports(body))return 0;
        if(side)return gait==Gait.Walk?(body is 801 or 1601?60:64):40;
        if(lead)return body switch {501=>68,1701=>46,_=>48};
        return gait switch
        {
            Gait.Idle=>body switch {101 or 301=>140,401=>114,701=>108,1001 or 1301=>120,_=>160},
            Gait.Walk=>body switch {201 or 801 or 1401=>60,1301=>68,1801=>58,_=>64},
            Gait.Run=>body==1801?42:40,
            Gait.Sprint=>body==1301?44:40,
            _=>0
        };
    }

    internal static bool Required(byte j)=>j is 1 or 3 or 4 or 5 or 6 or 11 or 18 or 19 or 22 or 29 or 30 or 33 or 34 or 35 or
        44 or 45 or 46 or 47 or 48 or 52 or 53 or 59 or 60 or 64 or 65;

    internal static bool Bind(ReadOnlySpan<Joint> bank,ReadOnlySpan<string?> names,ReadOnlySpan<short> parents,
        Dictionary<string,int> lookup,Span<int> indices,out int mapped,out string missing)
    {
        mapped=0;missing="n_root";
        lookup.Clear();indices.Fill(-1);
        if(names.Length<2 || names.Length>PoseEdits.Limit || names[0]!="n_root" || parents.Length<names.Length ||
           bank.Length!=indices.Length || bank.Length==0 || bank[0].Index!=1)return false;
        for(int i=0;i<names.Length;i++)
            if(names[i] is { } name && !lookup.TryAdd(name,i))lookup[name]=-1;
        if(lookup["n_root"]!=0)return false;
        for(int j=0;j<bank.Length;j++)
        {
            ref readonly var b=ref bank[j];
            if(lookup.TryGetValue(b.Name,out int n) && n>0 && parents[n]>=0 && parents[n]<n &&
                names[parents[n]]==b.Parent && lookup[b.Parent]==parents[n])
            {indices[j]=n;mapped++;continue;}
            // A missing tail, extra hair rig or absent garment helpers are normal.
            if(Required(b.Index)){missing=b.Name;return false;}
        }
        missing="";return true;
    }

    internal static BonePose ToSource(BonePose value,float ratio)
    {
        if(ratio!=1)value.Offset.Y/=ratio;
        return value;
    }
    internal static BonePose ToBody(BonePose value,float ratio)
    {
        if(ratio!=1)value.Offset.Y*=ratio;
        return value;
    }

    // A visual trim is added once, after terrain solving. The offset is
    // excluded from contact history and never becomes player movement.
    // Transform world up through the two parent frames in reverse order.
    internal static Vector3 Trim(PoseEdits stage,int waist,float cm,Quaternion world,Vector3 scale,
        Quaternion root,Vector3 rootScale)
    {
        cm=HeightTrim.Clamp(cm);
        static bool Safe(Vector3 s)=>s.X is >.05f and <20f && s.Y is >.05f and <20f && s.Z is >.05f and <20f;
        if(cm==0 || waist<=0 || waist>=PoseEdits.Limit || !stage.Dirty[waist] || !stage.Translate[waist] ||
            !Safe(scale) || !Safe(rootScale) || !(world.LengthSquared() is >.91f and <1.09f) ||
            !(root.LengthSquared() is >.91f and <1.09f))return default;
        var modelDelta=Vector3.Transform(new Vector3(0,.01f*cm,0),Quaternion.Conjugate(Quaternion.Normalize(world)))/scale;
        var localDelta=Vector3.Transform(modelDelta,Quaternion.Conjugate(Quaternion.Normalize(root)))/rootScale;
        ref var value=ref stage.Values[waist];
        var target=value.Offset+localDelta;
        if(!(target.LengthSquared()<4f))return default;
        value.Offset=target;
        return modelDelta;
    }
}
