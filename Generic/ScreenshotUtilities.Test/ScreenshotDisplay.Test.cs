using KNARZhelper.ScreenshotsCommon.Models;
using System;
using System.IO;
using Xunit;

namespace ScreenshotUtilities.Test;

public class ScreenshotDisplayTest : IDisposable
{
    private const string FullUrl = "https://x/full.jpg";
    private const string ThumbUrl = "https://x/thumb.jpg";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ScreenshotDisplayTest", Guid.NewGuid().ToString("N"));

    public ScreenshotDisplayTest() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    private string CreateFile(string name)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, [1]);
        return path;
    }

    [Fact]
    public void WebScreenshotWithCachedThumbnailShowsTheThumbnailEverywhere()
    {
        var thumb = CreateFile("thumb.jpg");
        var screenshot = new Screenshot(FullUrl) { ThumbnailPath = ThumbUrl, DownloadedThumbnailPath = thumb };

        Assert.Equal(thumb, screenshot.DisplayThumbnail);
        Assert.Equal(thumb, screenshot.PreviewPath);
        Assert.Equal(FullUrl, screenshot.DisplayPath);
        Assert.False(screenshot.CanBeOpened);
        Assert.False(screenshot.IsVideo);
    }

    [Fact]
    public void WebScreenshotWithoutCachedThumbnailNeverFallsBackToAUrl()
    {
        var legacyDownload = CreateFile("full.jpg");
        var screenshot = new Screenshot(FullUrl) { ThumbnailPath = ThumbUrl, DownloadedPath = legacyDownload };

        Assert.Null(screenshot.DisplayThumbnail);
        Assert.Null(screenshot.PreviewPath);
        Assert.Equal(FullUrl, screenshot.DisplayPath);
        Assert.False(screenshot.CanBeOpened);
    }

    [Fact]
    public void LocalImageShowsItsFileAndCanBeOpened()
    {
        var path = CreateFile("local.png");
        var screenshot = new Screenshot(path);

        Assert.Equal(path, screenshot.DisplayThumbnail);
        Assert.Equal(path, screenshot.PreviewPath);
        Assert.Equal(path, screenshot.DisplayPath);
        Assert.True(screenshot.CanBeOpened);
        Assert.False(screenshot.IsVideo);

        var thumb = CreateFile("local_thumb.jpg");
        screenshot.DownloadedThumbnailPath = thumb;

        Assert.Equal(thumb, screenshot.DisplayThumbnail);
        Assert.Equal(path, screenshot.PreviewPath);
    }

    [Fact]
    public void LocalVideoIsAVideo()
    {
        var path = CreateFile("local.mp4");
        var screenshot = new Screenshot(path) { Type = MediaType.PromoVideo };

        Assert.True(screenshot.IsVideo);
        Assert.True(screenshot.CanBeOpened);
        Assert.Equal(path, screenshot.PreviewPath);
    }

    [Theory]
    [InlineData("https://x/movie.mp4")]
    [InlineData("http://x/movie.mp4")]
    public void WebVideoIsNotAVideoAndShowsOnlyItsCachedThumbnail(string url)
    {
        var screenshot = new Screenshot(url) { Type = MediaType.PrivateVideo, ThumbnailPath = ThumbUrl };

        Assert.False(screenshot.IsVideo);
        Assert.False(screenshot.CanBeOpened);
        Assert.Null(screenshot.DisplayThumbnail);
        Assert.Null(screenshot.PreviewPath);

        var thumb = CreateFile("movie_thumb.jpg");
        screenshot.DownloadedThumbnailPath = thumb;

        Assert.Equal(thumb, screenshot.PreviewPath);
    }
}
