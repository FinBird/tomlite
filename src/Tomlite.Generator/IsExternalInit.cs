// netstandard2.0 does not define IsExternalInit, which the C# 9+ record and
// init accessors the models below rely on require at runtime. The generator
// assembly is compile-time-only, so a type-forwarding-free local shim is the
// standard fix for analyzer/generator projects on this TFM.
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }
}
