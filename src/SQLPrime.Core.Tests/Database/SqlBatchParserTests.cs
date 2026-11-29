using SQLPrime.Core.Database;
using Xunit;

namespace SQLPrime.Core.Tests.Database;

public sealed class SqlBatchParserTests
{
    [Fact]
    public void SplitsStandaloneGoAndPreservesAbsoluteStartLines()
    {
        var batches = SqlBatchParser.Parse("SELECT 1;\nGO\n\nSELECT 2;\nGO -- next batch\n");
        Assert.Equal(2, batches.Count);
        Assert.Equal(1, batches[0].StartLine);
        Assert.Equal(4, batches[1].StartLine);
        Assert.Equal(1, batches[1].RepeatCount);
        Assert.Contains("SELECT 2", batches[1].Text);
    }

    [Fact]
    public void DoesNotSplitGoInsideStringsOrComments()
    {
        var script = "SELECT N'first\nGO\nlast';\n/* comment\nGO\nend */\nSELECT 2;\nGO\nSELECT 3;";
        var batches = SqlBatchParser.Parse(script);
        Assert.Equal(2, batches.Count);
        Assert.Contains("GO", batches[0].Text);
        Assert.Equal(9, batches[1].StartLine);
    }

    [Fact]
    public void ReadsGoRepeatCount()
    {
        var batches = SqlBatchParser.Parse("PRINT 'hello';\nGO 3\n");
        Assert.Single(batches);
        Assert.Equal(3, batches[0].RepeatCount);
    }

    [Theory]
    [InlineData("GO 0")]
    [InlineData("GO 1001")]
    [InlineData("GO twice")]
    public void RejectsInvalidGoRepeatCount(string go)
    {
        Assert.Throws<FormatException>(() => SqlBatchParser.Parse($"SELECT 1;\n{go}\n"));
    }
}
