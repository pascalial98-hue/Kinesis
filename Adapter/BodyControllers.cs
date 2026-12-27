using System.Runtime.CompilerServices;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.STD;
using FFXIVClientStructs.STD.Helper;
using Controller = FFXIVClientStructs.Interop.Pointer<FFXIVClientStructs.FFXIV.Client.Graphics.Animation.AnimationController>;

namespace Kinesis;

// API 15 hosts have shipped more than one ClientStructs field signature.
// Resolve the public name AND type once. Keep each signature in its own JIT
// boundary so a missing member cannot prevent Observe or Beat from compiling.
internal static class BodyControllers
{
    private enum Shape { Unknown, Fixed, Legacy, Pooled }
    private static readonly Shape Layout=DetectSafely();
    private static Shape DetectSafely()
    {
        try{return Detect();}
        catch(TypeLoadException){return Shape.Unknown;}
        catch(MissingMemberException){return Shape.Unknown;}
    }
    internal static string Signature=>Layout.ToString();
    private static Shape Detect()
    {
        var type=typeof(PartialSkeleton);
        if(Pooled(type.GetField("AnimationControllersFixed")?.FieldType))return Shape.Fixed;
        var standard=type.GetField("AnimationControllers")?.FieldType;
        if(standard==typeof(StdSet<Controller>))return Shape.Legacy;
        return Pooled(standard)?Shape.Pooled:Shape.Unknown;

        static bool Pooled(Type? t)=>t is {IsGenericType:true} && t.GetGenericTypeDefinition()==typeof(StdSet<,>) &&
            t.GetGenericArguments() is [var item,var pool] && item==typeof(Controller) && pool==typeof(MemoryPool);
    }

    // The cursor borrows the original tree. Never copy, allocate, free or modify a host set.
    internal static bool TryOpen(ref PartialSkeleton part,
        out RedBlackTree<Controller,Controller,DefaultKeyExtractor<Controller>>.Enumerator cursor)
    {
        switch(Layout)
        {
            case Shape.Legacy: return Legacy(ref part,out cursor);
            case Shape.Fixed:
            case Shape.Pooled: return Pool(ref part,out cursor);
            default: throw new MissingFieldException(nameof(PartialSkeleton),"AnimationControllers");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Legacy(ref PartialSkeleton part,
        out RedBlackTree<Controller,Controller,DefaultKeyExtractor<Controller>>.Enumerator cursor)
    {
#pragma warning disable CS0618 // The non-pooled field is the only one on older API 15 hosts.
        ref var set=ref part.AnimationControllers;
#pragma warning restore CS0618
        if(set.LongCount is <=0 or >256){cursor=default;return false;}
        cursor=set.GetEnumerator();
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Pool(ref PartialSkeleton part,
        out RedBlackTree<Controller,Controller,DefaultKeyExtractor<Controller>>.Enumerator cursor)
    {
        ref var set=ref (Layout==Shape.Fixed?ref FixedSet(ref part):ref RenamedSet(ref part));
        if(set.LongCount is <=0 or >256){cursor=default;return false;}
        cursor=set.GetEnumerator();
        return true;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field,Name="AnimationControllersFixed")]
    private static extern ref StdSet<Controller,MemoryPool> FixedSet(ref PartialSkeleton part);
    [UnsafeAccessor(UnsafeAccessorKind.Field,Name="AnimationControllers")]
    private static extern ref StdSet<Controller,MemoryPool> RenamedSet(ref PartialSkeleton part);
}
