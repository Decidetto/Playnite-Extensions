using ImageMagick;
using KNARZhelper.FilesCommon;
using KNARZhelper.ScreenshotsCommon.Models;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ScreenshotUtilities.Test;

public class ScreenshotThumbnailTest : IDisposable
{
    private const string FullUrl = "https://x/full.jpg";
    private const string ThumbUrl = "https://x/thumb.png?w=1";
    private const int Height = 10;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ScreenshotThumbnailTest", Guid.NewGuid().ToString("N"));
    private readonly ConcurrentDictionary<string, int> _requests = new();
    private Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;

    public ScreenshotThumbnailTest()
    {
        Directory.CreateDirectory(_folder);
        _respond = (_, _) => Task.FromResult(Ok(FullImage));
    }

    public void Dispose() => Directory.Delete(_folder, true);

    private static byte[] FullImage { get; } = new MagickImage(MagickColors.Red, 40, 20).ToByteArray(MagickFormat.Png);

    private static byte[] ThumbImage { get; } = new MagickImage(MagickColors.Blue, 4, 2).ToByteArray(MagickFormat.Png);

    private class CountingHandler(ScreenshotThumbnailTest test) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            test._requests.AddOrUpdate(request.RequestUri.AbsoluteUri, 1, (_, n) => n + 1);
            return test._respond(request, cancellationToken);
        }
    }

    private FileDownloader Downloader => new(new HttpClient(new CountingHandler(this)));

    private static HttpResponseMessage Ok(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private int Requests(string url) => _requests.TryGetValue(url, out var n) ? n : 0;

    private Task<bool> Cache(Screenshot screenshot, bool replaceExisting = false, CancellationToken token = default)
        => screenshot.CacheThumbnailAsync(_folder, Height, replaceExisting, Downloader, token);

    [Fact]
    public async Task DistinctThumbnailIsSavedByteIdenticalAndFullImageIsNeverRequested()
    {
        _respond = (_, _) => Task.FromResult(Ok(ThumbImage));
        var screenshot = new Screenshot(FullUrl) { ThumbnailPath = ThumbUrl };

        Assert.True(await Cache(screenshot));

        Assert.Equal(Path.Combine(_folder, $"{screenshot.Id}_thumb.png"), screenshot.DownloadedThumbnailPath);
        Assert.Equal(ThumbImage, File.ReadAllBytes(screenshot.DownloadedThumbnailPath));
        Assert.Equal(1, Requests(ThumbUrl));
        Assert.Equal(0, Requests(FullUrl));
    }

    [Theory]
    [InlineData("https://x/full.jpg?w=4000", "https://x/full.jpg?w=200", ".jpg")]
    [InlineData("https://x/img.php?id=1", "https://x/img.php?id=1&size=thumb", ".jpg")]
    public async Task ThumbnailDifferingOnlyInTheQueryIsSavedAsDelivered(string fullUrl, string thumbUrl, string extension)
    {
        _respond = (_, _) => Task.FromResult(Ok(ThumbImage));
        var screenshot = new Screenshot(fullUrl) { ThumbnailPath = thumbUrl };

        Assert.True(await Cache(screenshot));

        Assert.Equal(Path.Combine(_folder, $"{screenshot.Id}_thumb{extension}"), screenshot.DownloadedThumbnailPath);
        Assert.Equal(ThumbImage, File.ReadAllBytes(screenshot.DownloadedThumbnailPath));
        Assert.Equal(1, Requests(thumbUrl));
        Assert.Equal(0, Requests(fullUrl));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(FullUrl)]
    [InlineData("https://x/full.jpg#preview")]
    public async Task WithoutDistinctThumbnailFullImageIsFetchedOnceAndShrunk(string thumbnailPath)
    {
        var screenshot = new Screenshot(FullUrl) { ThumbnailPath = thumbnailPath };

        Assert.True(await Cache(screenshot));

        Assert.Equal(Path.Combine(_folder, $"{screenshot.Id}_thumb.jpg"), screenshot.DownloadedThumbnailPath);
        Assert.Single(_requests);
        Assert.Equal(1, Requests(FullUrl));
        using (var thumb = new MagickImage(screenshot.DownloadedThumbnailPath))
        {
            Assert.Equal((uint)Height, thumb.Height);
            Assert.Equal(MagickFormat.Jpeg, thumb.Format);
        }

        Assert.Equal([screenshot.DownloadedThumbnailPath], Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task CachedThumbnailMeansZeroRequests()
    {
        var screenshot = new Screenshot(FullUrl) { ThumbnailPath = ThumbUrl };
        var existing = Path.Combine(_folder, $"{screenshot.Id}_thumb.png");
        File.WriteAllBytes(existing, [7]);
        screenshot.DownloadedThumbnailPath = existing;

        Assert.False(await Cache(screenshot));

        Assert.Equal(existing, screenshot.DownloadedThumbnailPath);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task ExistingThumbFileIsAdoptedWithoutRequest()
    {
        var screenshot = new Screenshot(FullUrl);
        var existing = Path.Combine(_folder, $"{screenshot.Id}_thumb.jpg");
        File.WriteAllBytes(existing, [7]);

        Assert.True(await Cache(screenshot));

        Assert.Equal(existing, screenshot.DownloadedThumbnailPath);
        Assert.Empty(_requests);
    }

    [Theory]
    [InlineData("thumb.jpg")]
    [InlineData(@"game2\thumb.jpg")]
    [InlineData(@"game\..\thumb.jpg")]
    public async Task ThumbnailOutsideTheFolderIsNotAdoptedButFetchedIntoIt(string outsideRelative)
    {
        var folder = Path.Combine(_folder, "game");
        var outside = Path.Combine(_folder, outsideRelative);
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outside)));
        File.WriteAllBytes(outside, [7]);
        var screenshot = new Screenshot(FullUrl) { DownloadedThumbnailPath = outside };

        Assert.True(await screenshot.CacheThumbnailAsync(folder, Height, false, Downloader, CancellationToken.None));

        Assert.Equal(Path.Combine(folder, $"{screenshot.Id}_thumb.jpg"), screenshot.DownloadedThumbnailPath);
        Assert.Equal(1, Requests(FullUrl));
        Assert.Equal([7], File.ReadAllBytes(outside));
    }

    [Fact]
    public async Task ThumbnailOutsideTheFolderIsDroppedWhenTheFetchFails()
    {
        _respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var folder = Path.Combine(_folder, "game");
        Directory.CreateDirectory(folder);
        var outside = Path.Combine(_folder, "thumb.jpg");
        File.WriteAllBytes(outside, [7]);
        var screenshot = new Screenshot(FullUrl) { DownloadedThumbnailPath = outside };

        Assert.True(await screenshot.CacheThumbnailAsync(folder, Height, false, Downloader, CancellationToken.None));

        Assert.Null(screenshot.DownloadedThumbnailPath);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public async Task ReplaceExistingFetchesAgain()
    {
        var screenshot = new Screenshot(FullUrl);
        var existing = Path.Combine(_folder, $"{screenshot.Id}_thumb.jpg");
        File.WriteAllBytes(existing, [7]);
        screenshot.DownloadedThumbnailPath = existing;

        Assert.True(await Cache(screenshot, replaceExisting: true));

        Assert.Equal(1, Requests(FullUrl));
        Assert.NotEqual([7], File.ReadAllBytes(existing));
    }

    [Fact]
    public async Task VideoOnlyGetsItsThumbnailFetched()
    {
        _respond = (_, _) => Task.FromResult(Ok(ThumbImage));
        var screenshot = new Screenshot("https://x/movie.mp4") { Type = MediaType.PromoVideo, ThumbnailPath = ThumbUrl };

        Assert.True(await Cache(screenshot));

        Assert.Equal(1, Requests(ThumbUrl));
        Assert.Single(_requests);
        Assert.Equal(ThumbImage, File.ReadAllBytes(screenshot.DownloadedThumbnailPath));
    }

    [Fact]
    public async Task VideoWithoutThumbnailIsNeverFetched()
    {
        var screenshot = new Screenshot("https://x/movie.jpg") { Type = MediaType.PromoVideo };

        Assert.False(await Cache(screenshot));

        Assert.Empty(_requests);
        Assert.Null(screenshot.DownloadedThumbnailPath);
    }

    [Fact]
    public async Task FullImageWithoutSupportedExtensionIsNeverFetched()
    {
        var screenshot = new Screenshot("https://x/page.html");

        Assert.False(await Cache(screenshot));

        Assert.Empty(_requests);
    }

    [Fact]
    public async Task FailureLeavesPathEmptyAndSecondRunRetries()
    {
        _respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var screenshot = new Screenshot(FullUrl);

        Assert.False(await Cache(screenshot));
        Assert.True(string.IsNullOrEmpty(screenshot.DownloadedThumbnailPath));
        Assert.Empty(Directory.GetFiles(_folder));

        _respond = (_, _) => Task.FromResult(Ok(FullImage));

        Assert.True(await Cache(screenshot));
        Assert.Equal(2, Requests(FullUrl));
        Assert.True(File.Exists(screenshot.DownloadedThumbnailPath));
    }

    [Fact]
    public async Task EmptyDeliveredThumbnailIsNotWrittenAndSecondRunRetries()
    {
        _respond = (_, _) => Task.FromResult(Ok([]));
        var screenshot = new Screenshot(FullUrl) { ThumbnailPath = ThumbUrl };

        Assert.False(await Cache(screenshot));
        Assert.Null(screenshot.DownloadedThumbnailPath);
        Assert.Empty(Directory.GetFiles(_folder));

        _respond = (_, _) => Task.FromResult(Ok(ThumbImage));

        Assert.True(await Cache(screenshot));
        Assert.Equal(2, Requests(ThumbUrl));
        Assert.Equal(ThumbImage, File.ReadAllBytes(screenshot.DownloadedThumbnailPath));
    }

    [Theory]
    [InlineData("html", true)]
    [InlineData("html", false)]
    [InlineData("random", true)]
    [InlineData("random", false)]
    [InlineData("truncated png", true)]
    [InlineData("truncated png", false)]
    [InlineData("truncated jpeg", true)]
    [InlineData("truncated jpeg", false)]
    [InlineData("svg", true)]
    [InlineData("svg", false)]
    public async Task UndecodableDeliveredBytesAreNotCachedAndSecondRunRetries(string body, bool distinct)
    {
        var bytes = Undecodable(body);
        _respond = (_, _) => Task.FromResult(Ok(bytes));
        var screenshot = new Screenshot(FullUrl) { ThumbnailPath = distinct ? ThumbUrl : null };

        Assert.False(await Cache(screenshot));
        Assert.Null(screenshot.DownloadedThumbnailPath);
        Assert.Empty(Directory.GetFiles(_folder));

        await Cache(screenshot);

        Assert.Equal(2, Requests(distinct ? ThumbUrl : FullUrl));
    }

    private static byte[] Undecodable(string body)
    {
        switch (body)
        {
            case "html":
                return Encoding.UTF8.GetBytes("<html><body>error 500 please retry</body></html>");
            case "random":
                var random = new byte[256];
                new Random(1).NextBytes(random);
                return random;
            case "truncated png":
                return FullImage.Take(FullImage.Length / 2).ToArray();
            case "svg":
                // ImageMagick decodes SVG, the viewer's WPF decoder doesn't.
                return Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"><rect width=\"10\" height=\"10\" fill=\"red\"/></svg>");
            default:
                var jpeg = new MagickImage(MagickColors.Red, 400, 200).ToByteArray(MagickFormat.Jpg);
                return jpeg.Take(jpeg.Length / 2).ToArray();
        }
    }

    [Theory]
    [InlineData("png", true)]
    [InlineData("png", false)]
    [InlineData("jpeg", true)]
    [InlineData("jpeg", false)]
    [InlineData("animated gif", true)]
    [InlineData("animated gif", false)]
    public async Task DecodableDeliveredBytesAreCached(string format, bool distinct)
    {
        var bytes = Decodable(format);
        _respond = (_, _) => Task.FromResult(Ok(bytes));
        var screenshot = new Screenshot(FullUrl) { ThumbnailPath = distinct ? ThumbUrl : null };

        Assert.True(await Cache(screenshot));
        Assert.True(File.Exists(screenshot.DownloadedThumbnailPath));

        if (distinct)
        {
            Assert.Equal(bytes, File.ReadAllBytes(screenshot.DownloadedThumbnailPath));
        }
    }

    private static byte[] Decodable(string format)
    {
        switch (format)
        {
            case "png":
                return FullImage;
            case "jpeg":
                return new MagickImage(MagickColors.Red, 40, 20).ToByteArray(MagickFormat.Jpg);
            default:
                using (var frames = new MagickImageCollection())
                {
                    frames.Add(new MagickImage(MagickColors.Red, 8, 8));
                    frames.Add(new MagickImage(MagickColors.Blue, 8, 8));
                    return frames.ToByteArray(MagickFormat.Gif);
                }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyExistingThumbFileIsFetchedAgain(bool namedInJson)
    {
        var screenshot = new Screenshot(FullUrl) { ThumbnailPath = ThumbUrl };
        var empty = Path.Combine(_folder, $"{screenshot.Id}_thumb.png");
        File.WriteAllBytes(empty, []);
        screenshot.DownloadedThumbnailPath = namedInJson ? empty : null;
        _respond = (_, _) => Task.FromResult(Ok(ThumbImage));

        await Cache(screenshot);

        Assert.Equal(1, Requests(ThumbUrl));
        Assert.Equal(empty, screenshot.DownloadedThumbnailPath);
        Assert.Equal(ThumbImage, File.ReadAllBytes(empty));
    }

    [Fact]
    public async Task MissingThumbFileIsClearedWhenTheFetchFails()
    {
        _respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var screenshot = new Screenshot(FullUrl);
        screenshot.DownloadedThumbnailPath = Path.Combine(_folder, $"{screenshot.Id}_thumb.jpg");

        Assert.True(await Cache(screenshot));

        Assert.Null(screenshot.DownloadedThumbnailPath);
        Assert.Equal(1, Requests(FullUrl));
    }

    [Fact]
    public async Task FileNotNamedAsTheScreenshotsThumbnailIsNotAdopted()
    {
        var screenshot = new Screenshot(FullUrl);
        var legacy = Path.Combine(_folder, $"{screenshot.Id}.jpg");
        File.WriteAllBytes(legacy, [7]);
        screenshot.DownloadedThumbnailPath = legacy;

        Assert.True(await Cache(screenshot));

        Assert.Equal(Path.Combine(_folder, $"{screenshot.Id}_thumb.jpg"), screenshot.DownloadedThumbnailPath);
        Assert.Equal(1, Requests(FullUrl));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GroupWhoseSaveFailsDoesNotStopTheOtherGroups(bool refreshAll)
    {
        var blocker = Path.Combine(_folder, "blocker");
        File.WriteAllBytes(blocker, [1]);
        var failing = new Screenshot("https://x/a.jpg");
        var other = new Screenshot("https://x/b.jpg");
        var groups = new ScreenshotGroups
        {
            new ScreenshotGroup { BasePath = _folder, FileName = Path.Combine(blocker, "group.json"), Screenshots = { failing } },
            new ScreenshotGroup { BasePath = _folder, Screenshots = { other } },
        };

        if (refreshAll)
        {
            await groups.RefreshAllThumbnailsAsync(Height, default, Downloader, CancellationToken.None);
        }
        else
        {
            await groups.CacheThumbnailsAsync(Height, Downloader, CancellationToken.None);
        }

        Assert.True(File.Exists(other.DownloadedThumbnailPath));
    }

    [Fact]
    public async Task CancelledRunLeavesNoFile()
    {
        var requestStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _respond = async (_, token) =>
        {
            requestStarted.SetResult(true);
            await Task.Delay(Timeout.Infinite, token);
            return Ok(FullImage);
        };
        var screenshot = new Screenshot(FullUrl);
        using var cts = new CancellationTokenSource();

        var run = Cache(screenshot, token: cts.Token);
        await requestStarted.Task;
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Empty(Directory.GetFiles(_folder));
        Assert.True(string.IsNullOrEmpty(screenshot.DownloadedThumbnailPath));
    }
}
