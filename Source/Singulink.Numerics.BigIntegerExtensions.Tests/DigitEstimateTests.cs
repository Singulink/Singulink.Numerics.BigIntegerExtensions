extern alias BigIntegerExtensionsAssembly;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using BigIntegerExtensionsAssembly::Singulink.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shouldly;

namespace Singulink.Numerics.BigIntegerExtensions.Tests;

using BigIntegerExtensions = BigIntegerExtensionsAssembly::Singulink.Numerics.BigIntegerExtensions;

/// <summary>
/// Tests the private bit length based digit count estimate and the multiply helper it uses directly, since most errors in them only show for values with
/// billions of bits, which are too large for end-to-end tests.
/// </summary>
[TestClass]
public class DigitEstimateTests
{
    private const long MaxBitLength = 1L << 33;
    private const int DenseMaxBitLength = 16_000_000;

    // floor(log10(2) * 2^192). The exact floor(b * log10(2)) is floor(b * Log10Of2Times2Pow192 / 2^192) unless the fractional part is within b / 2^192 of
    // the next integer, which never happens in the accepted range (checked below).
    private static readonly BigInteger Log10Of2Times2Pow192 = BigInteger.Parse("04D104D427DE7FBCC47C4ACD605BE48BC13569862A1E8F9A4", NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static readonly BigInteger Ten = 10;

    private static readonly FloorLog10Pow2Function FloorLog10Pow2 = GetPrivateMethod<FloorLog10Pow2Function>("FloorLog10Pow2");
    private static readonly MultiplyHighFunction MultiplyHigh = GetPrivateMethod<MultiplyHighFunction>("MultiplyHigh");

    private delegate long FloorLog10Pow2Function(long bitLength, out bool previousIsLess);

    private delegate ulong MultiplyHighFunction(ulong left, ulong right, out ulong low);

    [TestMethod]
    public void ReferenceMatchesPowers()
    {
        // Checks the reference constant against real powers of 2 and 10.

        var pow2 = BigInteger.One;
        var nextPow10 = Ten;
        long floor = 0;

        for (long b = 1; b <= 5000; b++)
        {
            pow2 <<= 1;

            while (nextPow10 <= pow2)
            {
                nextPow10 *= 10;
                floor++;
            }

            ReferenceFloor(b).ShouldBe(floor, $"bit length {b}");
        }
    }

    [TestMethod]
    public void MultiplyHighMatchesBigInteger()
    {
        ulong[] edgeValues = [
            0,
            1,
            2,
            uint.MaxValue - 1,
            uint.MaxValue,
            (ulong)uint.MaxValue + 1,
            0x7FFFFFFFFFFFFFFF,
            0x8000000000000000,
            0xFFFFFFFF00000000,
            0x00000000FFFFFFFF,
            0x4D104D427DE7FBCC,
            ulong.MaxValue - 1,
            ulong.MaxValue,
        ];

        foreach (ulong left in edgeValues)
        {
            foreach (ulong right in edgeValues)
                CheckMultiplyHigh(left, right);
        }

        var random = new Random(20261128);
        byte[] buffer = new byte[16];

        for (int i = 0; i < 300_000; i++)
        {
            random.NextBytes(buffer);
            ulong left = BitConverter.ToUInt64(buffer, 0) >> random.Next(64);
            ulong right = BitConverter.ToUInt64(buffer, 8) >> random.Next(64);
            CheckMultiplyHigh(left, right);
        }

        static void CheckMultiplyHigh(ulong left, ulong right)
        {
            ulong high = MultiplyHigh(left, right, out ulong low);
            var product = (BigInteger)left * right;

            ((BigInteger)high).ShouldBe(product >> 64, $"{left:X} * {right:X}");
            ((BigInteger)low).ShouldBe(product & ulong.MaxValue, $"{left:X} * {right:X}");
        }
    }

    [TestMethod]
    public void DenseBitLengths()
    {
        // The reference is b * Log10Of2Times2Pow192 kept as an integer part and a 192-bit fractional part, advanced by addition.

        ulong a0 = (ulong)(Log10Of2Times2Pow192 & ulong.MaxValue);
        ulong a1 = (ulong)((Log10Of2Times2Pow192 >> 64) & ulong.MaxValue);
        ulong a2 = (ulong)(Log10Of2Times2Pow192 >> 128);

        ulong f0 = 0, f1 = 0, f2 = 0;
        long floor = 0;
        long previousFloor = -1;

        for (long b = 0; b <= DenseMaxBitLength; b++)
        {
            if (f2 == ulong.MaxValue && f1 == ulong.MaxValue)
                Assert.Fail($"Reference is ambiguous at bit length {b}.");

            long result = FloorLog10Pow2(b, out bool previousIsLess);

            if (result != floor || previousIsLess != (previousFloor < floor))
                Assert.Fail($"Bit length {b}: got ({result}, {previousIsLess}), expected ({floor}, {previousFloor < floor}).");

            previousFloor = floor;

            ulong n0 = f0 + a0;
            ulong carry = n0 < f0 ? 1UL : 0UL;

            ulong n1 = f1 + a1;
            ulong carry1 = n1 < f1 ? 1UL : 0UL;
            ulong n1c = n1 + carry;
            carry1 |= n1c < n1 ? 1UL : 0UL;

            ulong n2 = f2 + a2;
            ulong carry2 = n2 < f2 ? 1UL : 0UL;
            ulong n2c = n2 + carry1;
            carry2 |= n2c < n2 ? 1UL : 0UL;

            (f0, f1, f2) = (n0, n1c, n2c);
            floor += (long)carry2;
        }
    }

    [TestMethod]
    public void RandomBitLengths()
    {
        var random = new Random(20261129);
        byte[] buffer = new byte[8];

        for (int i = 0; i < 100_000; i++)
        {
            random.NextBytes(buffer);
            long b = (long)(BitConverter.ToUInt64(buffer, 0) % (MaxBitLength + 1));

            if (i % 4 is 0)
                b >>= random.Next(34);

            CheckBitLength(b);
        }
    }

    [TestMethod]
    public void WorstCaseBitLengths()
    {
        var bitLengths = GetClosestApproachBitLengths().ToList();

        // Closest approaches of b * log10(2) to an integer from below and from above in the accepted range.
        bitLengths.ShouldContain(1_923_400_330);
        bitLengths.ShouldContain(7_348_540_547);

        foreach (long b in bitLengths)
        {
            for (long d = -2; d <= 2; d++)
            {
                if (b + d is >= 0 and <= MaxBitLength)
                    CheckBitLength(b + d);
            }
        }

        CheckBitLength(MaxBitLength);
        CheckBitLength(MaxBitLength - 1);
    }

    [TestMethod]
    public void BitLengthOutOfRange()
    {
        foreach (long b in new[] { MaxBitLength + 1, MaxBitLength * 2, long.MaxValue, -1, long.MinValue })
            Should.Throw<OverflowException>(() => { FloorLog10Pow2(b, out _); }, $"bit length {b}");
    }

    [TestMethod]
    public void LargeValuesAtBoundaries()
    {
        // End-to-end checks above 100,000 bits, at bit lengths where b * log10(2) is close to an integer.

        foreach (int n in new[] { 21_306, 21_307, 30_103, 33_960, 33_961, 55_266 })
        {
            var pow10 = BigInteger.Pow(10, n);

            foreach (var value in new[] { pow10 - 1, -(pow10 - 1) })
            {
                value.CountDigits().ShouldBe(n, $"10^{n} - 1");
                value.CountDigitsAndTrailingZeros().ShouldBe((n, 0), $"10^{n} - 1");
            }

            foreach (var value in new[] { pow10, pow10 + 1, -pow10, -(pow10 + 1) })
                value.CountDigits().ShouldBe(n + 1, $"10^{n} (+ 1)");

            (pow10 + 1).CountDigitsAndTrailingZeros().ShouldBe((n + 1, 0), $"10^{n} + 1");
        }

        foreach (int b in new[] { 70_777, 112_816, 183_593, 325_147 })
        {
            int digits = checked((int)ReferenceFloor(b) + 1);
            var pow2 = BigInteger.One << b;

            foreach (var value in new[] { pow2 - 1, pow2, pow2 + 1, -(pow2 - 1), -(pow2 + 1) })
                value.CountDigits().ShouldBe(digits, $"2^{b} +/- 1");

            (pow2 - 1).CountDigitsAndTrailingZeros().ShouldBe((digits, 0), $"2^{b} - 1");
            (pow2 + 1).CountDigitsAndTrailingZeros().ShouldBe((digits, 0), $"2^{b} + 1");
        }
    }

    private static void CheckBitLength(long b)
    {
        long result = FloorLog10Pow2(b, out bool previousIsLess);
        long expected = ReferenceFloor(b);
        bool expectedPreviousIsLess = b is 0 || ReferenceFloor(b - 1) < expected;

        if (result != expected || previousIsLess != expectedPreviousIsLess)
            Assert.Fail($"Bit length {b}: got ({result}, {previousIsLess}), expected ({expected}, {expectedPreviousIsLess}).");
    }

    private static long ReferenceFloor(long b)
    {
        var product = b * Log10Of2Times2Pow192;
        long floor = (long)(product >> 192);

        // log10(2) is between Log10Of2Times2Pow192 / 2^192 and (Log10Of2Times2Pow192 + 1) / 2^192, so both bounds must have the same floor.
        if ((long)((product + b) >> 192) != floor)
            Assert.Fail($"Reference is ambiguous at bit length {b}.");

        return floor;
    }

    /// <summary>
    /// Gets the denominators of the convergents and semiconvergents of log10(2) up to the maximum bit length, which are the bit lengths where b * log10(2)
    /// comes closer to an integer than at any smaller bit length.
    /// </summary>
    private static IEnumerable<long> GetClosestApproachBitLengths()
    {
        // Continued fraction expansion of Log10Of2Times2Pow192 / 2^192, which matches log10(2) far beyond the denominators needed here.

        var numerator = Log10Of2Times2Pow192;
        var denominator = BigInteger.One << 192;
        long previousQ = 0, q = 1;

        while (!numerator.IsZero)
        {
            var term = BigInteger.DivRem(denominator, numerator, out var remainder);
            (denominator, numerator) = (numerator, remainder);

            for (long j = 1; j <= term; j++)
            {
                long semiconvergent = previousQ + (j * q);

                if (semiconvergent > MaxBitLength)
                    yield break;

                yield return semiconvergent;
            }

            (previousQ, q) = (q, previousQ + ((long)term * q));
        }
    }

    private static T GetPrivateMethod<T>(string name)
        where T : Delegate
    {
        var method = typeof(BigIntegerExtensions).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
        method.ShouldNotBeNull($"private method {name}");
        return (T)method.CreateDelegate(typeof(T));
    }
}