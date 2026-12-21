#if NETSTANDARD2_1
namespace System.Runtime.CompilerServices
{
    // record / init を netstandard2.1 で使うために必要
    internal static class IsExternalInit { }
}
#endif
