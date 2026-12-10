using StageTourCustomSongs.Charts;
using Xunit;

namespace StageTourCustomSongs.Tests;

public class SpanIndexTests
{
    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(99, true)]
    [InlineData(100, false)]   // the end is not inside
    [InlineData(150, true)]    // inside the long span that started earlier
    [InlineData(250, true)]
    [InlineData(400, false)]
    [InlineData(500, true)]    // two spans start here
    [InlineData(505, true)]
    [InlineData(510, false)]
    public void ContainsMatchesAPlainScan(long tick, bool expected)
    {
        var spans = new[] { (0L, 100L), (120L, 300L), (200L, 210L), (500L, 502L), (500L, 510L) };
        Assert.Equal(expected, new SpanIndex(spans).Contains(tick));
    }

    [Fact]
    public void AnEmptyIndexContainsNothing() => Assert.False(new SpanIndex(System.Array.Empty<(long, long)>()).Contains(0));
}
