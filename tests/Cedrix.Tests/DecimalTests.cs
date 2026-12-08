using Cedrix.Extensions;
using Xunit;

namespace Cedrix.Tests;

public class DecimalTests
{
    [Theory]
    [InlineData("1.0", 10000L)]
    [InlineData("1.00", 10000L)]
    [InlineData("-0.5", -5000L)]
    [InlineData("-1.2345", -12345L)]
    [InlineData("0.0001", 1L)]
    [InlineData("-0.0001", -1L)]
    [InlineData("00.000", 0L)]
    [InlineData("-0.0", 0L)]
    [InlineData("922337203685477.5807", long.MaxValue)]
    [InlineData("-922337203685477.5808", long.MinValue)]
    public void ParsesToTheScaledInteger(string text, long scaled)
    {
        Assert.Equal(new DecimalValue(scaled), DecimalValue.Parse(text));
    }

    [Theory]
    [InlineData(".1")]
    [InlineData("1.")]
    [InlineData("1")]
    [InlineData("1.0.")]
    [InlineData("1.a")]
    [InlineData("0.12345")]
    [InlineData("-.")]
    [InlineData("-.5")]
    [InlineData("-1.-5")]
    [InlineData("--1.0")]
    [InlineData("+1.0")]
    [InlineData("1_0.0")]
    [InlineData(" 1.0")]
    [InlineData("922337203685477.5808")]
    [InlineData("-922337203685477.5809")]
    [InlineData("99999999999999999999999.0")]
    [InlineData("")]
    public void RejectsInvalidText(string text)
    {
        Assert.Null(DecimalValue.Parse(text));
    }

    [Fact]
    public void EqualValuesHashAlike()
    {
        Assert.Equal(DecimalValue.Parse("1.0")!.GetHashCode(), DecimalValue.Parse("1.0000")!.GetHashCode());
    }
}
