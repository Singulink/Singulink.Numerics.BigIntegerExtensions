#if !NET7_0_OR_GREATER

namespace Singulink.Numerics;

/// <summary>
/// Polyfilled native integer members for targets before .NET 7, where <c>nint</c> does not expose the <see cref="System.IntPtr"/> static members.
/// </summary>
internal static class NativeIntegerPolyfills
{
    extension(nint)
    {
        /// <summary>
        /// Gets the size of a native integer in bytes.
        /// </summary>
        public static int Size => System.IntPtr.Size;
    }
}

#endif