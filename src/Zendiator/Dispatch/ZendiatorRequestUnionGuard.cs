using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Zendiator.Dispatch;

[EditorBrowsable(EditorBrowsableState.Never)]
public static class ZendiatorRequestUnionGuard
{
    public static void ThrowIfEmpty<TUnion>(in TUnion request) where TUnion : struct
    {
        ref var storage = ref Unsafe.AsRef(in request);
        var size = Unsafe.SizeOf<TUnion>();
        if (size == IntPtr.Size
            ? Unsafe.As<TUnion, nint>(ref storage) == 0
            : !MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<TUnion, byte>(ref storage), size).ContainsAnyExcept((byte)0))
            throw InvalidCase();
    }

    public static ArgumentException InvalidCase() => new("Request union must contain a declared request case.", "request");
}
