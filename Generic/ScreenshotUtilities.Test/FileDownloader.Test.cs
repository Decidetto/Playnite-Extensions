using KNARZhelper.FilesCommon;
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ScreenshotUtilities.Test;

public class FileDownloaderTest
{
    private class FakeHandler(Func<CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(cancellationToken);
    }

    [Fact]
    public async Task DownloadReturnsResponseBytes()
    {
        var downloader = new FileDownloader(new HttpClient(new FakeHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }))));

        Assert.Equal([1, 2, 3], await downloader.DownloadFileAsync(new Uri("https://x/a.jpg"), CancellationToken.None));
    }

    [Fact]
    public async Task CancellingTheTokenAbortsTheRequest()
    {
        var requestStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handlerSawCancel = false;
        var downloader = new FileDownloader(new HttpClient(new FakeHandler(async token =>
        {
            requestStarted.SetResult(true);
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException)
            {
                handlerSawCancel = true;
                throw;
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        })));
        using var cts = new CancellationTokenSource();

        var download = downloader.DownloadFileAsync(new Uri("https://x/a.jpg"), cts.Token);
        await requestStarted.Task;
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        Assert.True(handlerSawCancel);
    }

    [Fact]
    public async Task ErrorStatusThrows()
    {
        var downloader = new FileDownloader(new HttpClient(new FakeHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)))));

        await Assert.ThrowsAsync<HttpRequestException>(() => downloader.DownloadFileAsync(new Uri("https://x/a.jpg"), CancellationToken.None));
    }
}
