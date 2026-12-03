using ScreenshotUtilities.ViewModels;
using System.Linq;
using Xunit;

namespace ScreenshotUtilities.Test;

public class ScreenshotViewerViewModelTest
{
    [Fact]
    public void StandInsCoverTheWidthIncludingTheirMargins() => Assert.Equal(9, ScreenshotViewerViewModel.StandInCount(1920, 120));

    [Fact]
    public void WidthThatIsAnExactMultipleNeedsNoExtraStandIn() => Assert.Equal(10, ScreenshotViewerViewModel.StandInCount(1640, 90));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void InvalidWidthGivesNoStandIns(double width) => Assert.Equal(0, ScreenshotViewerViewModel.StandInCount(width, 120));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void InvalidThumbnailHeightGivesNoStandIns(double thumbnailHeight) => Assert.Equal(0, ScreenshotViewerViewModel.StandInCount(1920, thumbnailHeight));

    [Fact]
    public void PartlyCoveredWidthRoundsUp() => Assert.Equal(9, ScreenshotViewerViewModel.StandInCount(1782, 120));

    [Theory]
    [InlineData(1e12, 50)]
    [InlineData(double.MaxValue, 120)]
    public void HugeWidthGivesAUsableCount(double width, double thumbnailHeight)
    {
        var count = ScreenshotViewerViewModel.StandInCount(width, thumbnailHeight);

        Assert.True(count >= 0);
        // The binding builds its items with Range; it must not throw (not enumerated here).
        Enumerable.Range(0, count);
    }
}
