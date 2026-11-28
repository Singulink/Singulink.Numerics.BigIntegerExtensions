using System;
using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
#if !NET
using System.Linq.Expressions;
#endif
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Singulink.Numerics;

/// <summary>
/// Provides useful extension methods for <see cref="BigInteger"/> values.
/// </summary>
public static partial class BigIntegerExtensions
{
    /// <summary>
    /// The largest bit length that <see cref="FloorLog10Pow2(long, out bool)"/> accepts. Values with more bits have more than <see cref="int.MaxValue"/>
    /// digits.
    /// </summary>
    private const long MaxBitLength = 1L << 33;

    /// <summary>
    /// floor(log10(2) * 2^64).
    /// </summary>
    private const ulong Log10Of2 = 0x4D104D427DE7FBCC;

    private static readonly BigInteger Ten = 10;
    private static readonly BigInteger MinusTen = -10;
    private static readonly BigInteger UInt64Max = ulong.MaxValue;
    private static readonly BigInteger MinusUInt64Max = -(BigInteger)ulong.MaxValue;
    private static readonly BigInteger Int64Min = long.MinValue;

#if NET
    private static readonly BigInteger UInt128Max = UInt128.MaxValue;
    private static readonly BigInteger MinusUInt128Max = -(BigInteger)UInt128.MaxValue;
#endif

    private static readonly FieldInfo? BitsField = GetBitsField();

#if !NET
    // Reading the field through FieldInfo takes microseconds on .NET Framework, so compiled getters are used when possible.
    private static readonly Func<BigInteger, uint[]?>? UInt32BitsGetter = CreateBitsGetter<uint[]>();
    private static readonly Func<BigInteger, nuint[]?>? NativeUIntBitsGetter = CreateBitsGetter<nuint[]>();
#endif

    private static readonly BitsLayout BitsFieldLayout = GetBitsFieldLayout();
    private static readonly BigIntegerPowCache Pow10 = BigIntegerPowCache.GetCache(10);

#if !NET
    private static readonly ulong[] UInt64Powers10 = [
        1,
        10,
        100,
        1000,
        10000,
        100000,
        1000000,
        10000000,
        100000000,
        1000000000,
        10000000000,
        100000000000,
        1000000000000,
        10000000000000,
        100000000000000,
        1000000000000000,
        10000000000000000,
        100000000000000000,
        1000000000000000000,
        10000000000000000000,
    ];
#endif

    /// <summary>
    /// Describes the internal storage layout of the BigInteger magnitude bits.
    /// </summary>
    private enum BitsLayout
    {
        /// <summary>
        /// Layout is unknown so optimizations that depend on it are disabled.
        /// </summary>
        Unsupported,

        /// <summary>
        /// Magnitude is stored as a little-endian array of 32-bit words (all runtimes up to and including .NET 10).
        /// </summary>
        UInt32Array,

        /// <summary>
        /// Magnitude is stored as a little-endian array of native-sized words (.NET 11+).
        /// </summary>
        NativeUIntArray,
    }

    /// <summary>
    /// Gets a value indicating whether optimizations that depend on expected BigInteger structure internals are enabled.
    /// </summary>
    /// <remarks>
    /// Optimizations for this version of the library are enabled as long as BigInteger's internal representation matches expectations that the optimizations
    /// depend on, which at the time of release of this version of the library is true for all supported runtimes up to and including .NET 11. Both the
    /// 32-bit word magnitude storage used by runtimes up to .NET 10 and the native word magnitude storage introduced in .NET 11 are supported. A warning is
    /// emitted to the debug console and optimizations are disabled if other changes to the BigInteger internals are detected, as there are plans to eventually
    /// reimplement the type to utilize a 2's complement internal representation instead of the current sign-magnitude representation. A new version of the
    /// library will be released if/when that happens to accommodate the new implementation.
    /// </remarks>
    public static bool OptimizationsEnabled => BitsFieldLayout is not BitsLayout.Unsupported;

    /// <summary>
    /// Calculates the number of base 10 digits in the value. Zero values return 1.
    /// </summary>
    public static int CountDigits(this BigInteger value)
    {
        if (value.IsZero || (value < Ten && value > MinusTen))
            return 1;

        return CountDigitsImpl(value);
    }

    /// <summary>
    /// Calculates the number of base 10 digits and trailing zeros in the value. Zero values return 1 digit and 0 trailing zeros.
    /// </summary>
    public static (int Digits, int TrailingZeros) CountDigitsAndTrailingZeros(this BigInteger value)
    {
        if (value.IsZero || (value < Ten && value > MinusTen))
            return (1, 0);

        if (!value.IsEven)
            return (CountDigitsImpl(value), 0);

        if (OptimizationsEnabled)
        {
            value = BigInteger.Abs(value);

            if (value <= UInt64Max)
                return SmallCount((ulong)value);

#if NET
            if (value <= UInt128Max)
                return MediumCount((UInt128)value);
#endif

            return LargeBitFieldCount(GetBits(ref value));
        }

        // Optimizations are disabled so BigInteger internal implementation changed. Avoid Abs() when possible since it probably switched to 2's complement
        // meaning Abs() is slow and allocates.

        if (value.Sign > 0)
        {
            if (value <= UInt64Max)
                return SmallCount((ulong)value);

#if NET
            if (value <= UInt128Max)
                return MediumCount((UInt128)value);
#endif
        }
        else
        {
            if (value >= Int64Min)
                return SmallCount((ulong)(-(long)value));

            if (value >= MinusUInt64Max)
                return SmallCount((ulong)BigInteger.Abs(value));

#if NET
            if (value >= MinusUInt128Max)
                return MediumCount((UInt128)BigInteger.Abs(value));
#endif
        }

        return LargeStringCount(value);

        // Local functions:

        static (int Digits, int TrailingZeros) SmallCount(ulong mantissa)
        {
            Debug.Assert(mantissa != 0, "unexpected zero value");

            int trailingZeros = 0;
            int digits = 1;

            while (true)
            {
                ulong remainder;

#if NET
                (mantissa, remainder) = ulong.DivRem(mantissa, 10);
#else
                (mantissa, remainder) = DivRem(mantissa, 10);
#endif
                if (remainder != 0)
                    break;

                trailingZeros++;
                digits++;
            }

            while (mantissa != 0)
            {
                mantissa /= 10;
                digits++;
            }

            return (digits, trailingZeros);
        }

#if NET
        static (int Digits, int TrailingZeros) MediumCount(UInt128 mantissa)
        {
            Debug.Assert(mantissa != 0, "unexpected zero value");

            int trailingZeros = 0;
            int digits = 1;

            while (true)
            {
                UInt128 remainder;
                (mantissa, remainder) = UInt128.DivRem(mantissa, 10ul);

                if (remainder != 0)
                    break;

                trailingZeros++;
                digits++;
            }

            while (mantissa != 0)
            {
                mantissa /= 10;
                digits++;
            }

            return (digits, trailingZeros);
        }
#endif

        static (int Digits, int TrailingZeros) LargeBitFieldCount(ReadOnlySpan<uint> valueBits)
        {
            Debug.Assert(valueBits.Length > 0, "value too small to have bits array set");

            // First convert to base 10^9.
            const uint kuBase = 1000000000; // 10^9
            const int kcchBase = 9;

            int cuSrc = valueBits.Length;
            int cuMax = checked((cuSrc * 10 / 9) + 2);

            uint[]? rentedArray = null;
            Span<uint> rguDst = cuMax <= 128 ? stackalloc uint[128] : (rentedArray = ArrayPool<uint>.Shared.Rent(cuMax));

            int cuDst = 0;

            for (int iuSrc = cuSrc; --iuSrc >= 0;)
            {
                uint uCarry = valueBits[iuSrc];

                for (int iuDst = 0; iuDst < cuDst; iuDst++)
                {
                    Debug.Assert(rguDst[iuDst] < kuBase, "base 10^9 overflow");
                    ulong uuRes = MakeUInt64(rguDst[iuDst], uCarry);
                    rguDst[iuDst] = (uint)(uuRes % kuBase);
                    uCarry = (uint)(uuRes / kuBase);
                }

                if (uCarry != 0)
                {
                    rguDst[cuDst++] = uCarry % kuBase;
                    uCarry /= kuBase;
                    if (uCarry != 0)
                        rguDst[cuDst++] = uCarry;
                }
            }

            cuDst--;

            int digits = cuDst * kcchBase;

            int trailingZeros = 0;
            bool hitNonZero = false;

            for (int iuDst = 0; iuDst < cuDst; iuDst++)
            {
                uint uDig = rguDst[iuDst];
                Debug.Assert(uDig < kuBase, "base 10^9 overflow");

                for (int cch = kcchBase; --cch >= 0;)
                {
                    if (uDig % 10 == 0)
                    {
                        trailingZeros++;
                    }
                    else
                    {
                        hitNonZero = true;
                        uDig /= 10;
                        goto HitNonZero;
                    }

                    uDig /= 10;
                }
            }

        HitNonZero:

            for (uint uDig = rguDst[cuDst]; uDig != 0;)
            {
                digits++;

                if (!hitNonZero)
                {
                    if (uDig % 10 == 0)
                        trailingZeros++;
                    else
                        hitNonZero = true;
                }

                uDig /= 10;
            }

            if (rentedArray != null)
                ArrayPool<uint>.Shared.Return(rentedArray);

            return (digits, trailingZeros);
        }

        static (int Digits, int TrailingZeros) LargeStringCount(BigInteger value)
        {
            Debug.Assert(value != 0, "unexpected zero value");

            string s = value.ToString(CultureInfo.InvariantCulture);
            int trailingZeros = 0;

            for (int i = s.Length - 1; s[i] == '0'; i--)
                trailingZeros++;

            return (value.Sign < 0 ? s.Length - 1 : s.Length, trailingZeros);
        }
    }

    private static int CountDigitsImpl(BigInteger value)
    {
        value = BigInteger.Abs(value);

        // A value with bit length b satisfies 2^(b-1) <= value < 2^b, so its digit count is either floor((b-1) * log10(2)) + 1 or floor(b * log10(2)) + 1.
        // Both are calculated exactly with integer arithmetic. When they differ, the power of 10 between 2^(b-1) and 2^b determines which one it is.

#if NET
        long bitLength = value.GetBitLength();
#else
        if (value <= UInt64Max)
            return CountDigits((ulong)value);

        long bitLength = GetBitLength(value);
#endif
        long floor = FloorLog10Pow2(bitLength, out bool powerOf10InRange);

        // When a power of 10 lies between 2^(b-1) and 2^b it is 10^floor, and values below it have one digit less.

        if (powerOf10InRange && value < Pow10.Get(checked((int)floor)))
            return (int)floor;

        return checked((int)(floor + 1));
    }

    /// <summary>
    /// Calculates floor(bitLength * log10(2)) exactly and determines whether floor((bitLength - 1) * log10(2)) is one less, which is the case when a power
    /// of 10 lies between 2^(bitLength - 1) and 2^bitLength. Throws <see cref="OverflowException"/> if the bit length is negative or greater than <see
    /// cref="MaxBitLength"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The result is the high word of bitLength * <see cref="Log10Of2"/>. Since log10(2) * 2^64 = <see cref="Log10Of2"/> + d with d below 0.281, it is
    /// bitLength * log10(2) - bitLength * d / 2^64 rounded down, which is too small only if bitLength * log10(2) is less than bitLength * d / 2^64 (at most
    /// 1.31 * 10^-10 in the accepted range) above an integer. In the accepted range it never gets closer than 4.73 * 10^-10 above one (at a bit length of
    /// 7,348,540,547), as verified exhaustively for every accepted bit length.</para>
    /// <para>
    /// Subtracting <see cref="Log10Of2"/> from the full product gives the product for bitLength - 1, so the floor for bitLength - 1 is one less exactly when
    /// that borrows from the high word, i.e. when the low word is less than <see cref="Log10Of2"/>.</para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long FloorLog10Pow2(long bitLength, out bool previousIsLess)
    {
        if ((ulong)bitLength > MaxBitLength)
            ThrowDigitCountOverflow();

        ulong floor = MultiplyHigh((ulong)bitLength, Log10Of2, out ulong low);
        previousIsLess = low < Log10Of2;

        return (long)floor;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDigitCountOverflow() => throw new OverflowException("The number of digits does not fit in an int.");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong MultiplyHigh(ulong left, ulong right, out ulong low)
    {
#if NET
        return Math.BigMul(left, right, out low);
#else
        ulong leftLow = (uint)left;
        ulong leftHigh = left >> 32;
        ulong rightLow = (uint)right;
        ulong rightHigh = right >> 32;

        ulong lowLow = leftLow * rightLow;
        ulong lowHigh = leftLow * rightHigh;
        ulong highLow = leftHigh * rightLow;
        ulong highHigh = leftHigh * rightHigh;

        ulong middle = (lowLow >> 32) + (uint)lowHigh + (uint)highLow;
        low = (middle << 32) | (uint)lowLow;

        return highHigh + (lowHigh >> 32) + (highLow >> 32) + (middle >> 32);
#endif
    }

#if !NET

    private static int CountDigits(ulong value)
    {
        // floor(bitLength * 1233 / 4096) is exactly floor(bitLength * log10(2)) for bit lengths up to 64, and the digit count is that or one more.
        int digits = (GetBitLength(value) * 1233) >> 12;
        return value >= UInt64Powers10[digits] ? digits + 1 : digits;
    }

    /// <summary>
    /// Gets the bit length of a value that is larger than <see cref="ulong.MaxValue"/>.
    /// </summary>
    private static long GetBitLength(BigInteger value)
    {
        Debug.Assert(value > UInt64Max, "value must be larger than ulong.MaxValue");

        if (OptimizationsEnabled)
        {
            var bits = GetBits(ref value);
            int topIndex = bits.Length - 1;

            // The top word is often zero, e.g. for about half of all multiplication results on .NET Framework, and the high half of the top native word is
            // zero whenever the value fits in its low half.
            while (bits[topIndex] == 0)
                topIndex--;

            return (topIndex * 32L) + GetBitLength(bits[topIndex]);
        }

        byte[] bytes = value.ToByteArray();
        int topByteIndex = bytes.Length - 1;

        // Positive values can have a zero high byte to keep the sign bit clear.
        while (bytes[topByteIndex] == 0)
            topByteIndex--;

        return (topByteIndex * 8L) + GetBitLength(bytes[topByteIndex]);
    }

    private static int GetBitLength(ulong value)
    {
        int bitLength = 0;

        if (value > uint.MaxValue)
        {
            value >>= 32;
            bitLength += 32;
        }

        if (value > ushort.MaxValue)
        {
            value >>= 16;
            bitLength += 16;
        }

        if (value > byte.MaxValue)
        {
            value >>= 8;
            bitLength += 8;
        }

        while (value != 0)
        {
            value >>= 1;
            bitLength++;
        }

        return bitLength;
    }

#endif

#if NETSTANDARD

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (ulong Quotient, ulong Remainder) DivRem(ulong left, ulong right)
    {
        ulong quotient = left / right;
        return (quotient, left - (quotient * right));
    }

#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong MakeUInt64(uint uHi, uint uLo)
    {
        const int KcbitUint = 32;
        return ((ulong)uHi << KcbitUint) | uLo;
    }

    /// <summary>
    /// Gets the magnitude of the value as little-endian 32-bit words. Optimizations must be enabled and the value must be too large to be stored inline
    /// (i.e. outside the range of <see cref="int"/>).
    /// </summary>
    private static ReadOnlySpan<uint> GetBits(ref BigInteger value) => GetBits(ref value, BitsFieldLayout);

    private static ReadOnlySpan<uint> GetBits(ref BigInteger value, BitsLayout layout)
    {
        Debug.Assert(layout is not BitsLayout.Unsupported, "bits field optimizations not enabled");

        // Native words are stored little-endian so on little-endian platforms they can be reinterpreted directly as little-endian 32-bit words. Any extra
        // zero high word this produces is harmless to the counting algorithm.

#if NET
        if (layout is BitsLayout.UInt32Array)
            return GetUInt32Bits(ref value);

        return MemoryMarshal.Cast<nuint, uint>(GetNativeUIntBits(ref value));
#else
        if (layout is BitsLayout.UInt32Array)
            return UInt32BitsGetter is not null ? UInt32BitsGetter(value) : (uint[]?)BitsField!.GetValueDirect(__makeref(value));

        var nativeBits = NativeUIntBitsGetter is not null ? NativeUIntBitsGetter(value) : (nuint[]?)BitsField!.GetValueDirect(__makeref(value));
        return MemoryMarshal.Cast<nuint, uint>(nativeBits);
#endif
    }

#if !NET
    private static Func<BigInteger, T?>? CreateBitsGetter<T>()
        where T : class
    {
        if (BitsField?.FieldType != typeof(T))
            return null;

        try
        {
            var valueParameter = Expression.Parameter(typeof(BigInteger), "value");
            return Expression.Lambda<Func<BigInteger, T?>>(Expression.Field(valueParameter, BitsField), valueParameter).Compile();
        }
        catch (Exception ex)
        {
            // Fall back to reading the field through FieldInfo.
            Trace.TraceWarning($"[BigIntegerExtensions] Could not compile BigInteger bits field getter: {ex.Message}");
            return null;
        }
    }
#endif

#if NET
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_bits")]
    private static extern ref uint[]? GetUInt32Bits(ref BigInteger value);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_bits")]
    private static extern ref nuint[]? GetNativeUIntBits(ref BigInteger value);
#endif

    private static FieldInfo? GetBitsField()
    {
        const BindingFlags bindingFlags = BindingFlags.NonPublic | BindingFlags.Instance;
        var fields = typeof(BigInteger).GetFields(bindingFlags);

        // Expected layout is a sign field and a magnitude bits field.

        if (fields.Length is not 2 || !fields.Any(f => f.FieldType == typeof(int)))
            return null;

        var bitsField = fields.FirstOrDefault(f => f.FieldType == typeof(uint[]) || f.FieldType == typeof(nuint[]));

#if NET
        // The UnsafeAccessor-based field access requires the field name to match.
        if (bitsField?.Name is not "_bits")
            return null;
#endif

        return bitsField;
    }

    private static BitsLayout GetBitsFieldLayout()
    {
#if DEBUG
        // Disable optimizations in debug mode so that those paths are also tested.
        Debug.WriteLine("[BigIntegerExtensions] WARNING: Optimizations disabled for debug build.");
        return BitsLayout.Unsupported;
#else
        if (BitsField is null)
        {
            Trace.TraceWarning("[BigIntegerExtensions] Optimizations disabled - unexpected BigInteger internal field layout.");
            return BitsLayout.Unsupported;
        }

        BitsLayout layout;

        if (BitsField.FieldType == typeof(uint[]))
        {
            layout = BitsLayout.UInt32Array;
        }
        else if (BitConverter.IsLittleEndian || nint.Size is 4)
        {
            layout = BitsLayout.NativeUIntArray;
        }
        else
        {
            Trace.TraceWarning("[BigIntegerExtensions] Optimizations disabled - big-endian native word BigInteger layout is not supported.");
            return BitsLayout.Unsupported;
        }

        // Test sample values to ensure the field contains the expected data (sign stored separately and magnitude stored as little-endian words).

        try
        {
            var testValue1 = new BigInteger(int.MinValue) * 2; // -2^32
            var testValue2 = (new BigInteger(3) << 32) + 7;

            if (testValue1.Sign is -1 && IsExpectedBits(GetBits(ref testValue1, layout), 0, 1) && IsExpectedBits(GetBits(ref testValue2, layout), 7, 3))
                return layout;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[BigIntegerExtensions] Optimizations disabled - error accessing BigInteger internal bits: {ex.Message}");
            return BitsLayout.Unsupported;
        }

        Trace.TraceWarning("[BigIntegerExtensions] Optimizations disabled - unexpected BigInteger internal bits representation.");
        return BitsLayout.Unsupported;

        static bool IsExpectedBits(ReadOnlySpan<uint> bits, uint low, uint high) => bits.Length is 2 && bits[0] == low && bits[1] == high;
#endif
    }
}