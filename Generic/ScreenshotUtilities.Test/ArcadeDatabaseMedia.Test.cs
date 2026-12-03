using KNARZhelper.ScreenshotsCommon.Models;
using ScreenshotUtilitiesArcadeDatabaseProvider;
using System.Collections.Generic;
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
    [InlineData("warnings", MediaType.Unknown, ArcadeDatabaseCategory.Excluded)]
    [InlineData("logos", MediaType.Logo, ArcadeDatabaseCategory.Excluded)]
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

    private static Screenshot Shot(string folder, string release = "209")
        => new($"https://adb.arcadeitalia.net/media/mame.current/{folder}/sf2.png?release={release}");

    [Fact]
    public void RemoveSwitchedOff_DropsEveryItemOfAKindThatIsOff_WhateverItsUrl()
    {
        var kept = Shot("ingames");
        List<Screenshot> screenshots = [Shot("pcbs", "100"), kept, Shot("pcbs", "209")];

        var removed = ArcadeDatabaseMedia.RemoveSwitchedOff(screenshots, c => c != ArcadeDatabaseCategory.CircuitBoards);

        Assert.True(removed);
        Assert.Same(kept, Assert.Single(screenshots));
    }

    [Fact]
    public void RemoveSwitchedOff_EveryKindOn_RemovesNothing()
    {
        List<Screenshot> screenshots = [Shot("ingames"), Shot("pcbs"), new(null)];

        var removed = ArcadeDatabaseMedia.RemoveSwitchedOff(screenshots, _ => true);

        Assert.False(removed);
        Assert.Equal(3, screenshots.Count);
    }

    [Fact]
    public void RemoveSwitchedOff_NullPath_CountsAsOther()
    {
        var kept = Shot("ingames");
        List<Screenshot> screenshots = [new(null), kept];

        var removed = ArcadeDatabaseMedia.RemoveSwitchedOff(screenshots, c => c != ArcadeDatabaseCategory.Other);

        Assert.True(removed);
        Assert.Same(kept, Assert.Single(screenshots));
    }
}
