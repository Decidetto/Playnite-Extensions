using ImageMagick;
using KNARZhelper.FilesCommon;
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ScreenshotUtilities.Test;

public class ScreenshotActionsTest : IDisposable
{
    private static readonly byte[] _png = new MagickImage(MagickColors.Red, 2, 2).ToByteArray(MagickFormat.Png);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ScreenshotActionsTest", Guid.NewGuid().ToString());
    private HttpResponseMessage _response = new(HttpStatusCode.OK) { Content = new ByteArrayContent(_png) };

    private class FixedHandler(ScreenshotActionsTest test) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(test._response);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private Task WithTempFile(Action<string> action) =>
        ScreenshotActions.WithTempFileAsync("https://x/a.png?t=1", new FileDownloader(new HttpClient(new FixedHandler(this))), _folder, action, CancellationToken.None);

    private string[] Files() => Directory.Exists(_folder) ? Directory.GetFiles(_folder) : [];

    [Fact]
    public async Task ActionGetsATempFileWithTheBytesThatIsDeletedAfterwards()
    {
        string received = null;
        byte[] content = null;

        await WithTempFile(file =>
        {
            received = file;
            content = File.ReadAllBytes(file);
        });

        Assert.Equal(_folder, Path.GetDirectoryName(received));
        Assert.Equal(".png", Path.GetExtension(received));
        Assert.Equal(_png, content);
        Assert.Empty(Files());
    }

    [Fact]
    public async Task TempFileIsDeletedWhenTheActionThrows()
    {
        var called = false;

        await WithTempFile(file =>
        {
            called = true;
            throw new InvalidOperationException("action failed");
        });

        Assert.True(called);
        Assert.Empty(Files());
    }

    [Fact]
    public async Task FailedFetchNeverCallsTheActionAndLeavesNoFile()
    {
        _response = new HttpResponseMessage(HttpStatusCode.NotFound);
        var called = false;

        await WithTempFile(_ => called = true);

        Assert.False(called);
        Assert.Empty(Files());
    }

    [Fact]
    public async Task HtmlBodyNeverCallsTheActionAndLeavesNoFile()
    {
        _response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html><body>blocked</body></html>", Encoding.UTF8, "text/html") };
        var called = false;

        await WithTempFile(_ => called = true);

        Assert.False(called);
        Assert.Empty(Files());
    }

    [Fact]
    public async Task EmptyBodyNeverCallsTheActionAndLeavesNoFile()
    {
        _response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
        var called = false;

        await WithTempFile(_ => called = true);

        Assert.False(called);
        Assert.Empty(Files());
    }

    [Theory]
    [InlineData(MagickFormat.Png)]
    [InlineData(MagickFormat.Jpg)]
    public async Task TruncatedImageNeverCallsTheActionAndLeavesNoFile(MagickFormat format)
    {
        var image = new MagickImage(MagickColors.Red, 400, 200).ToByteArray(format);
        _response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(image.Take(image.Length / 2).ToArray()) };
        var called = false;

        await WithTempFile(_ => called = true);

        Assert.False(called);
        Assert.Empty(Files());
    }
}
