using System.Reflection;
using System.Runtime.Versioning;
using Xunit;

namespace Cedrix.Tests;

public class TargetFrameworkTests
{
    /// <summary>Guards that each test project runs against the library build it is meant to test.</summary>
    [Fact]
    public void LibraryBuildUnderTestHasTheExpectedTargetFramework()
    {
#if CEDRIX_NETSTANDARD
        const string expected = ".NETStandard,Version=v2.0";
#else
        const string expected = ".NETCoreApp,Version=v10.0";
#endif
        var attribute = typeof(PolicySet).Assembly.GetCustomAttribute<TargetFrameworkAttribute>();

        Assert.NotNull(attribute);
        Assert.Equal(expected, attribute.FrameworkName);
    }
}
