extern alias BigIntegerExtensionsAssembly;
#if NETFRAMEWORK
using System.Reflection;
#endif
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shouldly;

namespace Singulink.Numerics.BigIntegerExtensions.Tests;

using BigIntegerExtensions = BigIntegerExtensionsAssembly::Singulink.Numerics.BigIntegerExtensions;

[TestClass]
public class OptimizationTests
{
    [TestMethod]
    public void OptimizationsEnabled()
    {
#if DEBUG
        BigIntegerExtensions.OptimizationsEnabled.ShouldBe(false);
#else
        BigIntegerExtensions.OptimizationsEnabled.ShouldBe(true);
#endif
    }

#if NETFRAMEWORK
    [TestMethod]
    public void CompiledBitsGetterAvailable()
    {
        // Reading the bits field through FieldInfo takes microseconds on .NET Framework, so the compiled getter must be available.
        var field = typeof(BigIntegerExtensions).GetField("UInt32BitsGetter", BindingFlags.NonPublic | BindingFlags.Static);
        field.ShouldNotBeNull();
        field.GetValue(null).ShouldNotBeNull();
    }
#endif
}