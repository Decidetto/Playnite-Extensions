using KNARZhelper.FilesCommon;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ScreenshotUtilities.Test;

public class FileDownloaderTest : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), nameof(FileDownloaderTest), Guid.NewGuid().ToString());

    public FileDownloaderTest() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    private string NewPath() => Path.Combine(_folder, $"{Guid.NewGuid()}.mp4");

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

    [Fact]
    public async Task DownloadToFileWritesTheResponseBody()
    {
        var path = NewPath();
        var downloader = new FileDownloader(new HttpClient(new FakeHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }))));

        await downloader.DownloadToFileAsync(new Uri("https://x/a.mp4"), path, CancellationToken.None);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
    }

    [Fact]
    public async Task CancellingADownloadToFileMidStreamLeavesNoFile()
    {
        var path = NewPath();
        var body = new StallingStream([1, 2, 3]);
        var downloader = new FileDownloader(new HttpClient(new FakeHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }))));
        using var cts = new CancellationTokenSource();

        var download = downloader.DownloadToFileAsync(new Uri("https://x/a.mp4"), path, cts.Token);
        await body.Stalled;
        Assert.True(File.Exists(path));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task FailedDownloadToFileLeavesNoFile()
    {
        var path = NewPath();
        var downloader = new FileDownloader(new HttpClient(new FakeHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)))));

        await Assert.ThrowsAsync<HttpRequestException>(() => downloader.DownloadToFileAsync(new Uri("https://x/a.mp4"), path, CancellationToken.None));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task AFailedCleanupKeepsTheDownloadsOwnError()
    {
        var path = NewPath();
        File.WriteAllBytes(path, [1]);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        var downloader = new FileDownloader(new HttpClient(new FakeHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)))));

        try
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => downloader.DownloadToFileAsync(new Uri("https://x/a.mp4"), path, CancellationToken.None));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }
}

/// <summary>
/// A response body that returns its bytes once, then waits until the read is cancelled.
/// </summary>
internal sealed class StallingStream(byte[] bytes) : Stream
{
    private readonly TaskCompletionSource<bool> _stalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _sent;

    public Task Stalled => _stalled.Task;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        if (!_sent)
        {
            _sent = true;
            Array.Copy(bytes, 0, buffer, offset, bytes.Length);
            return bytes.Length;
        }

        _stalled.TrySetResult(true);
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return 0;
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
