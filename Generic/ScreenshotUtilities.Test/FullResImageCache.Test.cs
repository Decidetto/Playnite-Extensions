using KNARZhelper.FilesCommon;
using KNARZhelper.ScreenshotsCommon.Models;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ScreenshotUtilities.Test;

public class FullResImageCacheTest : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "FullResImageCacheTest", Guid.NewGuid().ToString());
    private readonly ConcurrentDictionary<string, int> _requests = new();
    private Func<CancellationToken, Task<HttpResponseMessage>> _respond = _ => Task.FromResult(Ok([1, 2, 3]));

    private class CountingHandler(FullResImageCacheTest test) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            test._requests.AddOrUpdate(request.RequestUri.AbsoluteUri, 1, (_, n) => n + 1);
            return test._respond(cancellationToken);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private FullResImageCache NewCache() => new(new FileDownloader(new HttpClient(new CountingHandler(this))), _folder);

    private string[] SessionFiles() => Directory.Exists(_folder) ? Directory.GetFiles(_folder) : [];

    private static HttpResponseMessage Ok(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private static Screenshot Image(string name) => new($"https://x/{name}.jpg");

    private static Screenshot Video(string name) => new($"https://x/{name}.webm") { Type = MediaType.PromoVideo };

    private int Requests(Screenshot screenshot) => _requests.TryGetValue(screenshot.Path, out var n) ? n : 0;

    [Fact]
    public async Task ReusedScreenshotIsRequestedOnce()
    {
        using var cache = NewCache();
        var screenshot = Image("a");

        Assert.Equal([1, 2, 3], await cache.GetBytesAsync(screenshot));
        Assert.Equal([1, 2, 3], await cache.GetBytesAsync(screenshot));

        Assert.Equal(1, Requests(screenshot));
    }

    [Fact]
    public async Task ImagesSharingAnIdAreEachRequested()
    {
        using var cache = NewCache();
        var a = Image("a");
        var b = Image("b");
        b.Id = a.Id;

        await cache.GetBytesAsync(a);
        await cache.GetBytesAsync(b);

        Assert.Equal(1, Requests(a));
        Assert.Equal(1, Requests(b));
    }

    [Fact]
    public async Task VideosSharingAnIdGetTheirOwnSessionFiles()
    {
        using var cache = NewCache();
        var v1 = Video("v1");
        var v2 = Video("v2");
        v2.Id = v1.Id;

        var first = await cache.GetVideoFileAsync(v1);
        var second = await cache.GetVideoFileAsync(v2);

        Assert.NotEqual(first, second);
        Assert.Equal(1, Requests(v1));
        Assert.Equal(1, Requests(v2));
    }

    [Fact]
    public async Task PrefetchRequestsBothNeighboursWithWrapAround()
    {
        using var cache = NewCache();
        Screenshot[] list = [Image("a"), Image("b"), Image("c"), Image("d")];

        cache.Prefetch(list, 0);
        await cache.GetBytesAsync(list[1]);
        await cache.GetBytesAsync(list[3]);

        Assert.Equal(0, Requests(list[0]));
        Assert.Equal(1, Requests(list[1]));
        Assert.Equal(0, Requests(list[2]));
        Assert.Equal(1, Requests(list[3]));
    }

    [Fact]
    public void PrefetchNeverRequestsVideos()
    {
        using var cache = NewCache();

        cache.Prefetch([Video("v1"), Image("a"), Video("v2")], 1);

        Assert.Empty(_requests);
    }

    [Fact]
    public void PrefetchWithASingleEntryRequestsNothing()
    {
        using var cache = NewCache();

        cache.Prefetch([Image("a")], 0);

        Assert.Empty(_requests);
    }

    [Fact]
    public async Task DisposeCancelsInFlightFetches()
    {
        var requestStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handlerSawCancel = false;
        _respond = async token =>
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

            return Ok([1]);
        };
        var cache = NewCache();

        var fetch = cache.GetBytesAsync(Image("a"));
        await requestStarted.Task;
        cache.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fetch);
        Assert.True(handlerSawCancel);
    }

    [Fact]
    public async Task FailedFetchIsRetried()
    {
        using var cache = NewCache();
        var screenshot = Image("a");
        _respond = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        await Assert.ThrowsAsync<HttpRequestException>(() => cache.GetBytesAsync(screenshot));

        _respond = _ => Task.FromResult(Ok([4]));
        Assert.Equal([4], await cache.GetBytesAsync(screenshot));
        Assert.Equal(2, Requests(screenshot));
    }

    [Fact]
    public async Task VideoIsStreamedToASessionFileUnderTheTempFolder()
    {
        using var cache = NewCache();
        var video = new Screenshot("https://x/v.mp4?t=1") { Type = MediaType.PromoVideo };

        var file = await cache.GetVideoFileAsync(video);

        Assert.Equal(_folder, Path.GetDirectoryName(file));
        Assert.Equal(".mp4", Path.GetExtension(file));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(file));
    }

    [Fact]
    public async Task RevisitedVideoIsRequestedOnce()
    {
        using var cache = NewCache();
        var video = Video("v");

        var first = await cache.GetVideoFileAsync(video);
        var second = await cache.GetVideoFileAsync(video);

        Assert.Equal(first, second);
        Assert.Equal(1, Requests(video));
    }

    [Fact]
    public async Task FailedVideoDownloadIsRetried()
    {
        using var cache = NewCache();
        var video = Video("v");
        _respond = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        await Assert.ThrowsAsync<HttpRequestException>(() => cache.GetVideoFileAsync(video));

        _respond = _ => Task.FromResult(Ok([4]));
        Assert.Equal([4], File.ReadAllBytes(await cache.GetVideoFileAsync(video)));
        Assert.Equal(2, Requests(video));
    }

    [Fact]
    public async Task DisposeDeletesTheSessionVideoFiles()
    {
        var cache = NewCache();
        var first = await cache.GetVideoFileAsync(Video("v1"));
        var second = await cache.GetVideoFileAsync(Video("v2"));

        cache.Dispose();

        Assert.False(File.Exists(first));
        Assert.False(File.Exists(second));
    }

    [Fact]
    public async Task DisposeDuringAVideoDownloadLeavesNoFile()
    {
        var body = new StallingStream([1, 2, 3]);
        _respond = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        var cache = NewCache();

        var download = cache.GetVideoFileAsync(Video("v"));
        await body.Stalled;
        cache.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        Assert.Empty(SessionFiles());
    }

    [Fact]
    public void PrefetchNeverDownloadsVideoFiles()
    {
        using var cache = NewCache();

        cache.Prefetch([Video("v1"), Image("a"), Video("v2")], 1);

        Assert.Empty(SessionFiles());
    }

    [Fact]
    public void EmptyTempFolderDeletesLeftoverFiles()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllBytes(Path.Combine(_folder, $"{Guid.NewGuid()}.mp4"), [1]);
        File.WriteAllBytes(Path.Combine(_folder, $"{Guid.NewGuid()}.webm"), [2]);

        FullResImageCache.EmptyTempFolder(_folder);

        Assert.Empty(SessionFiles());
    }

    [Fact]
    public void EmptyTempFolderIgnoresAMissingFolder() => FullResImageCache.EmptyTempFolder(_folder);

    [Fact]
    public void EmptyTempFolderKeepsGoingPastALockedFile()
    {
        Directory.CreateDirectory(_folder);
        var locked = Path.Combine(_folder, "a.mp4");
        var free = Path.Combine(_folder, "b.mp4");
        File.WriteAllBytes(locked, [1]);
        File.WriteAllBytes(free, [2]);

        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            FullResImageCache.EmptyTempFolder(_folder);
        }

        Assert.True(File.Exists(locked));
        Assert.False(File.Exists(free));
    }
}
