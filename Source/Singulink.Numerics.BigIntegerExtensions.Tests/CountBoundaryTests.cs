extern alias BigIntegerExtensionsAssembly;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using BigIntegerExtensionsAssembly::Singulink.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shouldly;

namespace Singulink.Numerics.BigIntegerExtensions.Tests;

/// <summary>
/// Validates digit and trailing zero counts right at and around every power of 10 up to a large number of digits, which is where an inexact digit count
/// estimate is off by one, plus random values. Expected results are known by construction rather than derived from the values.
/// </summary>
[TestClass]
public class CountBoundaryTests
{
    private const int MaxDigits = 20_000;
    private const int MaxDenseTrailingZerosDigits = 1_500;

    [ClassInitialize]
    public static void Initialize(TestContext context)
    {
        // Avoids recalculating large powers of 10 for every count so the tests run quickly. Larger values are covered by the random value tests.
        BigIntegerPowCache.GetCache(10, MaxDigits + 1);
    }

    [TestMethod]
    public void PowerOfTenBoundaries()
    {
        var recentPowers = new Queue<BigInteger>(); // 10^(n - 20) to 10^(n - 1)
        var lower = BigInteger.One; // 10^(n - 1)

        for (int n = 1; n <= MaxDigits; n++)
        {
            var upper = lower * 10; // 10^n
            recentPowers.Enqueue(lower);

            if (recentPowers.Count > 20)
                recentPowers.Dequeue();

            // Even values with more than 128 bits always take a slow exact path for trailing zeros, so only check some of the larger ones.
            bool checkEven = n <= MaxDenseTrailingZerosDigits || n % 500 is 0;

            Check(lower, n, n - 1, checkEven);
            Check(lower + 1, n, 0, checkEven);
            Check(upper - 1, n, 0, checkEven);

            if (n >= 3)
                Check(upper - 101, n, 0, checkEven);

            if (n > 20)
            {
                var powers = recentPowers.ToArray();
                var pow10NMinus15 = powers[5];
                var pow10NMinus20 = powers[0];

                Check(upper - pow10NMinus15, n, n - 15, checkEven); // 15 leading 9s, then zeros
                Check(upper - pow10NMinus15 + 1, n, 0, checkEven); // 15 leading 9s, then zeros and a 1
                Check(upper - pow10NMinus20 - 1, n, 0, checkEven); // 19 leading 9s, an 8, then 9s
                Check(upper - (pow10NMinus20 * 3), n, n - 20, checkEven); // 19 leading 9s, a 7, then zeros
            }

            lower = upper;
        }

        static void Check(BigInteger value, int digits, int trailingZeros, bool checkEven)
        {
            CheckValue(value, digits, trailingZeros, checkEven);
            CheckValue(-value, digits, trailingZeros, checkEven);
        }
    }

    [TestMethod]
    public void TrailingZerosAtBoundaries()
    {
        var lower = BigInteger.One; // 10^(n - 1)

        for (int n = 1; n <= MaxDenseTrailingZerosDigits; n++)
        {
            var upper = lower * 10; // 10^n

            foreach (int zeros in new[] { 0, 1, 2, n / 3, n / 2, n - 9, n - 3, n - 2, n - 1 })
            {
                if (zeros < 0 || zeros >= n)
                    continue;

                var pow10Zeros = BigInteger.Pow(10, zeros);

                Check(lower + pow10Zeros, n, zeros); // 1, zeros, a 1, then the trailing zeros (or 2 then the zeros)
                Check(upper - pow10Zeros, n, zeros); // 9s, then the trailing zeros
                Check(upper - (pow10Zeros * 5), n, zeros); // 9s, a 5, then the trailing zeros
                Check((lower * 2) + (pow10Zeros * 7), n, zeros); // 2, zeros, a 7, then the trailing zeros (or 9 then the zeros)
            }

            lower = upper;
        }

        static void Check(BigInteger value, int digits, int trailingZeros)
        {
            CheckValue(value, digits, trailingZeros, true);
            CheckValue(-value, digits, trailingZeros, true);
        }
    }

    [TestMethod]
    public void RandomValues()
    {
        var random = new Random(20261127);
        var sb = new StringBuilder();

        for (int i = 0; i < 1000; i++)
        {
            int digits = (i % 20) switch
            {
                0 when i % 100 is 0 => random.Next(MaxDigits, MaxDigits + 5_000), // Past the cached powers of 10
                0 or 1 => random.Next(1_000, 10_000),
                < 10 => random.Next(40, 1_000),
                _ => random.Next(1, 40),
            };

            int trailingZeros = (i % 3) switch
            {
                0 => 0,
                1 => random.Next(0, Math.Min(digits, 30)),
                _ => random.Next(0, digits),
            };

            // Start some values with a run of 9s so they are just below a power of 10.
            int leadingNines = i % 4 is 0 ? random.Next(0, 25) : 0;
            int lastNonZeroIndex = digits - trailingZeros - 1;

            sb.Clear();
            sb.Append((char)('1' + random.Next(9)));

            for (int d = 1; d < digits; d++)
            {
                if (d > lastNonZeroIndex)
                    sb.Append('0');
                else if (d == lastNonZeroIndex)
                    sb.Append((char)('1' + random.Next(9)));
                else if (d <= leadingNines)
                    sb.Append('9');
                else
                    sb.Append((char)('0' + random.Next(10)));
            }

            var value = BigInteger.Parse(sb.ToString(), NumberStyles.None, CultureInfo.InvariantCulture);

            CheckValue(value, digits, trailingZeros, true);
            CheckValue(-value, digits, trailingZeros, true);
        }
    }

    private static void CheckValue(BigInteger value, int digits, int trailingZeros, bool checkEven)
    {
        value.CountDigits().ShouldBe(digits, $"digits of value with {digits} digits and {trailingZeros} trailing zeros");

        if (checkEven || !value.IsEven)
            value.CountDigitsAndTrailingZeros().ShouldBe((digits, trailingZeros), $"value with {digits} digits and {trailingZeros} trailing zeros");
    }
}