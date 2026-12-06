using Cedrix.Sample;
using Xunit;

namespace Cedrix.Tests;

public sealed class SampleProgramTests
{
    [Fact]
    public void RunWritesTheExpectedLines()
    {
        var output = new StringWriter();

        var exitCode = SampleProgram.Run(output);

        var nl = Environment.NewLine;
        var expected =
            "alice view vacation -> Allow (reasons: policy1; errors: none)" + nl +
            "bob view vacation -> Deny (reasons: none; errors: none)" + nl +
            "bob delete beach -> Deny (reasons: policy2; errors: none)" + nl +
            "bob delete beach -> Allow (reasons: policy1; errors: policy2)" + nl +
            "validation: valid (errors: 0; warnings: 0)" + nl;
        Assert.Equal(0, exitCode);
        Assert.Equal(expected, output.ToString());
    }
}
