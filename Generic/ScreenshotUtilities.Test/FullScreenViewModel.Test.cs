using ImageMagick;
using KNARZhelper.FilesCommon;
using KNARZhelper.ScreenshotsCommon.Models;
using ScreenshotUtilities.ViewModels;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ScreenshotUtilities.Test;

public class FullScreenViewModelTest : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "FullScreenViewModelTest", Guid.NewGuid().ToString());
    private readonly ConcurrentDictionary<string, Func<CancellationToken, Task<HttpResponseMessage>>> _responses = new();
    private readonly ConcurrentDictionary<string, int> _requests = new();
    private string _sessionFolder;

    public FullScreenViewModelTest()
    {
        Directory.CreateDirectory(_folder);
        _sessionFolder = Path.Combine(_folder, "session");
    }

    public void Dispose() => Directory.Delete(_folder, true);

    private class Handler(FullScreenViewModelTest test) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri.AbsoluteUri;
            test._requests.AddOrUpdate(url, 1, (_, n) => n + 1);
            return test._responses.TryGetValue(url, out var respond)
                ? respond(cancellationToken)
                : Task.FromResult(Png(1, 1));
        }
    }

    private static HttpResponseMessage Png(int width, int height) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(new MagickImage(MagickColors.Red, (uint)width, (uint)height).ToByteArray(MagickFormat.Png)) };

    private Screenshot WebImage(string name)
    {
        var thumbnail = Path.Combine(_folder, $"{name}_thumb.png");
        new MagickImage(MagickColors.Blue, 4, 2).Write(thumbnail, MagickFormat.Png);
        return new Screenshot($"https://x/{name}.jpg") { DownloadedThumbnailPath = thumbnail };
    }

    private FullScreenViewModel Open(params Screenshot[] screenshots)
    {
        var group = new ScreenshotGroup();
        foreach (var screenshot in screenshots)
        {
            group.Screenshots.Add(screenshot);
        }

        group.SelectedScreenshot = screenshots[0];
        return new FullScreenViewModel(null, group, new FileDownloader(new HttpClient(new Handler(this))), _sessionFolder);
    }

    [Fact]
    public async Task ShowsTheThumbnailUntilTheFullResImageArrives()
    {
        var a = WebImage("a");
        var release = new TaskCompletionSource<HttpResponseMessage>();
        _responses[a.Path] = _ => release.Task;

        var viewModel = Open(a);

        Assert.Equal(4, viewModel.CurrentImage.PixelWidth);
        Assert.True(viewModel.IsLoading);

        release.SetResult(Png(40, 20));
        await viewModel.CurrentLoad;

        Assert.Equal(40, viewModel.CurrentImage.PixelWidth);
        Assert.False(viewModel.IsLoading);
        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task LateImageIsNotShownAfterMovingOn()
    {
        var a = WebImage("a");
        var b = WebImage("b");
        var release = new TaskCompletionSource<HttpResponseMessage>();
        _responses[a.Path] = _ => release.Task;
        _responses[b.Path] = _ => Task.FromResult(Png(30, 10));

        var viewModel = Open(a, b);
        var loadA = viewModel.CurrentLoad;
        viewModel.SelectedGroup.SelectNextScreenshot();
        await viewModel.CurrentLoad;

        release.SetResult(Png(40, 20));
        await loadA;

        Assert.Equal(30, viewModel.CurrentImage.PixelWidth);
        Assert.False(viewModel.IsLoading);
    }

    [Fact]
    public async Task GoingBackToAnImageMakesNoNewRequest()
    {
        var a = WebImage("a");
        var b = WebImage("b");

        var viewModel = Open(a, b);
        await viewModel.CurrentLoad;
        viewModel.SelectedGroup.SelectNextScreenshot();
        await viewModel.CurrentLoad;
        viewModel.SelectedGroup.SelectPreviousScreenshot();
        await viewModel.CurrentLoad;

        Assert.Equal(1, _requests[a.Path]);
        Assert.Equal(1, _requests[b.Path]);
    }

    [Fact]
    public async Task FailedFetchKeepsTheThumbnailAndShowsAnError()
    {
        var a = WebImage("a");
        _responses[a.Path] = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        var viewModel = Open(a);
        await viewModel.CurrentLoad;

        Assert.Equal(4, viewModel.CurrentImage.PixelWidth);
        Assert.False(string.IsNullOrEmpty(viewModel.ErrorMessage));
        Assert.False(viewModel.IsLoading);
    }

    [Fact]
    public async Task CloseCancelsTheFetchSilentlyAndReleasesTheImage()
    {
        var a = WebImage("a");
        var requestStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handlerSawCancel = false;
        _responses[a.Path] = async token =>
        {
            requestStarted.TrySetResult(true);
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException)
            {
                handlerSawCancel = true;
                throw;
            }

            return Png(40, 20);
        };

        var viewModel = Open(a);
        await requestStarted.Task;
        viewModel.Close();
        await viewModel.CurrentLoad;

        Assert.True(handlerSawCancel);
        Assert.Null(viewModel.CurrentImage);
        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task WebVideoShowsItsThumbnailThenPlaysTheSessionFile()
    {
        var video = WebImage("v");
        video.Type = MediaType.PromoVideo;
        var a = WebImage("a");
        var release = new TaskCompletionSource<HttpResponseMessage>();
        _responses[video.Path] = _ => release.Task;

        var viewModel = Open(video, a);

        Assert.Equal(4, viewModel.CurrentImage.PixelWidth);
        Assert.True(viewModel.IsLoading);
        Assert.Null(viewModel.CurrentVideoFile);

        release.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
        await viewModel.CurrentLoad;

        Assert.Equal([1, 2, 3], File.ReadAllBytes(viewModel.CurrentVideoFile));
        Assert.Null(viewModel.CurrentImage);
        Assert.False(viewModel.IsLoading);

        var file = viewModel.CurrentVideoFile;
        viewModel.Close();

        Assert.Null(viewModel.CurrentVideoFile);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task LateVideoIsNotShownAfterMovingOn()
    {
        var video = WebImage("v");
        video.Type = MediaType.PromoVideo;
        var release = new TaskCompletionSource<HttpResponseMessage>();
        _responses[video.Path] = _ => release.Task;

        var viewModel = Open(video, WebImage("a"));
        var loadVideo = viewModel.CurrentLoad;
        viewModel.SelectedGroup.SelectNextScreenshot();
        await viewModel.CurrentLoad;

        release.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) });
        await loadVideo;

        Assert.Null(viewModel.CurrentVideoFile);
        Assert.Equal(1, viewModel.CurrentImage.PixelWidth);
    }

    [Fact]
    public async Task ScreenshotSharingItsIdWithANeighbourShowsItsOwnImage()
    {
        var a = WebImage("a");
        var b = WebImage("b");
        b.Id = a.Id;
        _responses[a.Path] = _ => Task.FromResult(Png(40, 20));
        _responses[b.Path] = _ => Task.FromResult(Png(50, 25));

        var viewModel = Open(a, b);
        await viewModel.CurrentLoad;

        Assert.Equal(40, viewModel.CurrentImage.PixelWidth);
        Assert.Equal(1, _requests[a.Path]);
    }

    [Fact]
    public async Task UnplayableVideoShowsTheLoadError()
    {
        var video = WebImage("v");
        video.Type = MediaType.PromoVideo;
        _responses[video.Path] = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html><body>blocked</body></html>") });

        var viewModel = Open(video);
        await viewModel.CurrentLoad;
        viewModel.VideoFailed(new Uri(viewModel.CurrentVideoFile), new InvalidOperationException("unplayable"));

        Assert.False(string.IsNullOrEmpty(viewModel.ErrorMessage));
        Assert.False(viewModel.IsLoading);
        Assert.Equal(4, viewModel.CurrentImage.PixelWidth);
    }

    [Fact]
    public async Task UnplayableVideoWithoutAnExceptionShowsTheLoadError()
    {
        var video = WebImage("v");
        video.Type = MediaType.PromoVideo;

        var viewModel = Open(video);
        await viewModel.CurrentLoad;
        viewModel.VideoFailed(new Uri(viewModel.CurrentVideoFile), null);

        Assert.False(string.IsNullOrEmpty(viewModel.ErrorMessage));
        Assert.False(viewModel.IsLoading);
        Assert.Equal(4, viewModel.CurrentImage.PixelWidth);
    }

    [Fact]
    public async Task VideoFailureWithoutSourceOrExceptionIsIgnored()
    {
        var video = WebImage("v");
        video.Type = MediaType.PromoVideo;

        var viewModel = Open(video);
        await viewModel.CurrentLoad;
        viewModel.VideoFailed(null, null);

        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task VideoFailureAfterMovingOnIsIgnored()
    {
        var video = WebImage("v");
        video.Type = MediaType.PromoVideo;

        var viewModel = Open(video, WebImage("a"));
        await viewModel.CurrentLoad;
        var failed = new Uri(viewModel.CurrentVideoFile);
        viewModel.SelectedGroup.SelectNextScreenshot();
        await viewModel.CurrentLoad;
        viewModel.VideoFailed(failed, new InvalidOperationException("unplayable"));

        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task PreviousVideosFailureIsIgnoredOnTheNextVideo()
    {
        var a = WebImage("a");
        a.Type = MediaType.PromoVideo;
        var b = WebImage("b");
        b.Type = MediaType.PromoVideo;

        var viewModel = Open(a, b);
        await viewModel.CurrentLoad;
        var failed = new Uri(viewModel.CurrentVideoFile);
        viewModel.SelectedGroup.SelectNextScreenshot();
        await viewModel.CurrentLoad;
        viewModel.VideoFailed(failed, new InvalidOperationException("unplayable"));
        viewModel.VideoFailed(null, new InvalidOperationException("unplayable"));

        Assert.NotNull(viewModel.CurrentVideoFile);
        Assert.Null(viewModel.ErrorMessage);
    }

    [Theory]
    [InlineData("dot-dot segment")]
    [InlineData("escaped letter in folder")]
    [InlineData("forward slashes")]
    public async Task UnplayableVideoShowsTheLoadErrorWhenTheTempFolderIsNotCanonical(string spelling)
    {
        _sessionFolder = spelling switch
        {
            "dot-dot segment" => Path.Combine(_folder, "x", "..", "x"),
            "escaped letter in folder" => Path.Combine(_folder, "r%41"),
            "forward slashes" => Path.Combine(_folder, "session").Replace('\\', '/'),
            _ => throw new ArgumentOutOfRangeException(nameof(spelling)),
        };
        var video = WebImage("v");
        video.Type = MediaType.PromoVideo;

        var viewModel = Open(video);
        await viewModel.CurrentLoad;
        viewModel.VideoFailed(new Uri(viewModel.CurrentVideoFile), new InvalidOperationException("unplayable"));

        Assert.False(string.IsNullOrEmpty(viewModel.ErrorMessage));
        Assert.False(viewModel.IsLoading);
        Assert.Equal(4, viewModel.CurrentImage.PixelWidth);
    }

    [Fact]
    public async Task LocalVideoFailureShowsNoError()
    {
        var file = Path.Combine(_folder, "local.mp4");
        File.WriteAllBytes(file, [1, 2, 3]);
        var video = new Screenshot(file) { Type = MediaType.PromoVideo };

        var viewModel = Open(video);
        await viewModel.CurrentLoad;
        viewModel.VideoFailed(new Uri(file), new InvalidOperationException("unplayable"));

        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task VideoFailureAfterCloseIsIgnored()
    {
        var video = WebImage("v");
        video.Type = MediaType.PromoVideo;

        var viewModel = Open(video);
        await viewModel.CurrentLoad;
        var failed = new Uri(viewModel.CurrentVideoFile);
        viewModel.Close();
        viewModel.VideoFailed(failed, new InvalidOperationException("unplayable"));

        Assert.Null(viewModel.ErrorMessage);
        Assert.Null(viewModel.CurrentImage);
    }

    [Fact]
    public async Task LocalScreenshotMakesNoRequestAndNoImage()
    {
        var file = Path.Combine(_folder, "local.png");
        new MagickImage(MagickColors.Green, 8, 8).Write(file, MagickFormat.Png);

        var viewModel = Open(new Screenshot(file), WebImage("a"));
        await viewModel.CurrentLoad;

        Assert.Null(viewModel.CurrentImage);
        Assert.Empty(_requests);
    }
}
