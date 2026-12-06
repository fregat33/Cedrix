using Xunit;

namespace Cedrix.Tests;

public class DependencyRuleTests
{
    [Fact]
    public void SyntaxFileReferringToEvaluationIsForbidden()
    {
        var result = DependencyRule.FindForbiddenImports("Syntax", "using Cedrix.Evaluation;");
        Assert.Equal(["Evaluation"], result);
    }

    [Fact]
    public void EvaluationFileMayReferToSyntaxAndModel()
    {
        var source = "using Cedrix.Syntax;\nvar x = typeof(Cedrix.Model.EntityUid);";
        Assert.Empty(DependencyRule.FindForbiddenImports("Evaluation", source));
    }

    [Fact]
    public void ModelFileMayReferToItself()
    {
        Assert.Empty(DependencyRule.FindForbiddenImports("Model", "Cedrix.Model.EntityUid"));
    }

    [Fact]
    public void LibrarySourcesFollowTheDependencyRule()
    {
        var root = FindRepositoryRoot();
        var failures = new List<string>();
        foreach (var module in DependencyRule.Modules)
        {
            var dir = Path.Combine(root, "src", "Cedrix", module);
            if (!Directory.Exists(dir))
            {
                continue;
            }
            foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                var parts = Path.GetRelativePath(dir, file).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Any(p => p == "bin" || p == "obj"))
                {
                    continue;
                }
                foreach (var forbidden in DependencyRule.FindForbiddenImports(module, File.ReadAllText(file)))
                {
                    failures.Add($"{file}: module {module} refers to forbidden module {forbidden}");
                }
            }
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Cedrix.slnx")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("Cedrix.slnx not found above " + AppContext.BaseDirectory);
    }
}
