using KNARZhelper.ScreenshotsCommon.Models;
using ScreenshotUtilitiesArcadeDatabaseProvider;
using Xunit;

namespace ScreenshotUtilities.Test;

public class ArcadeDatabaseMediaTest
{
    [Theory]
    [InlineData("ingames", MediaType.Screenshot, ArcadeDatabaseCategory.Screenshots)]
    [InlineData("gameovers", MediaType.Screenshot, ArcadeDatabaseCategory.Screenshots)]
    [InlineData("howtos", MediaType.ArcadeControlsInfo, ArcadeDatabaseCategory.Screenshots)]
    [InlineData("cpanels", MediaType.ArcadeControlPanel, ArcadeDatabaseCategory.Cabinet)]
    [InlineData("artworks_previews", MediaType.Artwork, ArcadeDatabaseCategory.Cabinet)]
    [InlineData("pcbs", MediaType.ArcadeCircuit, ArcadeDatabaseCategory.CircuitBoards)]
    [InlineData("flyers", MediaType.Advertisement, ArcadeDatabaseCategory.Other)]
    [InlineData("warnings", MediaType.Screenshot, ArcadeDatabaseCategory.Excluded)]
    [InlineData("logos", MediaType.Screenshot, ArcadeDatabaseCategory.Excluded)]
    [InlineData("somethingnew", MediaType.Unknown, ArcadeDatabaseCategory.Other)]
    public void Classify_UsesTheMediaFolderOfTheUrl(string folder, MediaType type, ArcadeDatabaseCategory category)
    {
        var result = ArcadeDatabaseMedia.Classify($"https://adb.arcadeitalia.net/media/mame.current/{folder}/sf2.png?release=209");

        Assert.Equal((type, category), result);
    }

    [Fact]
    public void Classify_SmallThumbnailUrl_SameAsFullUrl()
        => Assert.Equal(
            ArcadeDatabaseMedia.Classify("https://adb.arcadeitalia.net/media/mame.current/pcbs/sf2.png"),
            ArcadeDatabaseMedia.Classify("https://adb.arcadeitalia.net/media/mame.current/pcbs/small/sf2.png"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://adb.arcadeitalia.net/sf2.png")]
    public void Classify_UnparsableUrl_IsUnknownOther(string url)
        => Assert.Equal((MediaType.Unknown, ArcadeDatabaseCategory.Other), ArcadeDatabaseMedia.Classify(url));
}
