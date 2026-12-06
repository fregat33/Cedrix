using Xunit;

namespace Cedrix.Conformance;

public class ScoreTests
{
    [Fact]
    public void DecisionMatchesCases()
    {
        Assert.True(ConformanceScore.DecisionMatches("allow", "allow"));
        Assert.False(ConformanceScore.DecisionMatches("allow", "deny"));
        Assert.False(ConformanceScore.DecisionMatches("allow", null));
    }

    [Fact]
    public void ReasonMatchesCases()
    {
        Assert.True(ConformanceScore.ReasonMatches(["a", "b"], ["b", "a"]));
        Assert.True(ConformanceScore.ReasonMatches(["a"], ["a", "a"]));
        Assert.False(ConformanceScore.ReasonMatches(["a"], ["b"]));
        Assert.False(ConformanceScore.ReasonMatches(["a"], null));
    }

    [Fact]
    public void ErrorsMatchesCases()
    {
        Assert.True(ConformanceScore.ErrorsMatches(["a", "b"], ["b", "a"]));
        Assert.False(ConformanceScore.ErrorsMatches(["a"], []));
        Assert.False(ConformanceScore.ErrorsMatches([], null));
    }

    [Fact]
    public void ValidationMatchesCases()
    {
        Assert.True(ConformanceScore.ValidationMatches(true, true));
        Assert.True(ConformanceScore.ValidationMatches(false, false));
        Assert.False(ConformanceScore.ValidationMatches(true, false));
        Assert.False(ConformanceScore.ValidationMatches(false, null));
    }

    [Fact]
    public void RatchetReturnsMissingCommittedLines()
    {
        Assert.Equal(["corpus/x"], Ratchet.Check(["corpus/x", "corpus/y"], ["corpus/y"]));
        Assert.Empty(Ratchet.Check([], ["corpus/y"]));
    }
}

public class CorpusReaderTests
{
    [Fact]
    public void LoadsExactCounts()
    {
        var root = CorpusReader.FindRepositoryRoot();
        var corpus = CorpusReader.LoadCorpus(root);
        var hand = CorpusReader.LoadHandwritten(root);
        Assert.Equal(5485, corpus.Count);
        Assert.Equal(24, hand.Count);
        var first = hand.Single(t => t.Id == "decimal/1").Requests[0];
        Assert.Equal("allow", first.Decision);
        Assert.Equal(["policy0"], first.Reason);
    }
}
