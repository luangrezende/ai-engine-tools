using AIEngineTools.Core.Text;

namespace AIEngineTools.Tests.Unit;

public sealed class PluralTests
{
    [Theory]
    [InlineData(0, "file", "0 files")]
    [InlineData(1, "file", "1 file")]
    [InlineData(2, "fix", "2 fixes")]
    [InlineData(3, "process", "3 processes")]
    [InlineData(4, "pending item", "4 pending items")]
    [InlineData(1, "pending item", "1 pending item")]
    [InlineData(12000, "literal model ID", "12000 literal model IDs")]
    public void Count_uses_singular_only_for_one_and_pluralizes_the_last_word(long count, string noun, string expected) =>
        Assert.Equal(expected, Plural.Count(count, noun));
}
