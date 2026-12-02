using ImageMagick;
using KNARZhelper.FilesCommon;
using KNARZhelper.ScreenshotsCommon.Models;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ScreenshotUtilities.Test;

public class LocalScreenshotThumbnailTest : IDisposable
{
    private const int Height = 10;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "LocalScreenshotThumbnailTest", Guid.NewGuid().ToString("N"));
    private readonly Guid _gameId = Guid.NewGuid();
    private readonly string _basePath;
    private readonly string _groupFolder;
    private readonly string _sources;

    public LocalScreenshotThumbnailTest()
    {
        _basePath = Path.Combine(_root, "data");
        _groupFolder = Path.Combine(_basePath, _gameId.ToString(), Guid.NewGuid().ToString());
        _sources = Path.Combine(_root, "My Screenshots");
        Directory.CreateDirectory(_groupFolder);
        Directory.CreateDirectory(_sources);
    }

    public void Dispose() => Directory.Delete(_root, true);

    private static byte[] Png { get; } = new MagickImage(MagickColors.Red, 40, 20).ToByteArray(MagickFormat.Png);

    private class NoRequestsHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new InvalidOperationException($"Unexpected request to {request.RequestUri}");
    }

    private string Source(string name, byte[] bytes)
    {
        var path = Path.Combine(_sources, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // Path, content and write time of every file in the user's folder.
    private string[] SourcesSnapshot() => Directory.GetFiles(_sources)
        .Select(f => $"{f}|{Convert.ToBase64String(File.ReadAllBytes(f))}|{File.GetLastWriteTimeUtc(f).Ticks}")
        .ToArray();

    private (ScreenshotGroups Groups, ScreenshotGroup Group) Load(params Screenshot[] screenshots)
    {
        var groups = new ScreenshotGroups();
        groups.CreateGroupsFromFiles(_basePath, _gameId, false);

        var group = new ScreenshotGroup { BasePath = _groupFolder, Provider = new ScreenshotProvider("Local") };
        foreach (var screenshot in screenshots)
        {
            group.Screenshots.Add(screenshot);
        }

        groups.Add(group);

        return (groups, group);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThumbnailsAreBuiltInTheGameFolderAndSourcesStayUntouched(bool refreshAll)
    {
        var image = new Screenshot(Source("shot.png", Png));
        var video = new Screenshot(Source("clip.mp4", [1, 2, 3]));
        var (groups, group) = Load(image, video);
        var before = SourcesSnapshot();

        if (refreshAll)
        {
            await groups.RefreshAllThumbnailsAsync(Height, default, new FileDownloader(new HttpClient(new NoRequestsHandler())), CancellationToken.None);
        }
        else
        {
            await group.RefreshThumbnailsAsync(Height, false, CancellationToken.None);
        }

        groups.DeleteOrphanedFiles();

        Assert.Equal(Path.Combine(_groupFolder, $"{image.Id}_thumb.jpg"), image.DownloadedThumbnailPath);
        using (var thumb = new MagickImage(image.DownloadedThumbnailPath))
        {
            Assert.Equal((uint)Height, thumb.Height);
        }

        Assert.Equal(before, SourcesSnapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshAllToleratesAGroupWithoutProviderAndRefreshesTheOthers(bool filterByProvider)
    {
        var image = new Screenshot(Source("shot.png", Png));
        var (groups, group) = Load(image);
        group.Provider.Id = Guid.NewGuid();
        groups.Insert(0, new ScreenshotGroup("No screenshots found"));

        Assert.True(await groups.RefreshAllThumbnailsAsync(Height, filterByProvider ? group.Provider.Id : default, new FileDownloader(new HttpClient(new NoRequestsHandler())), CancellationToken.None));

        Assert.True(File.Exists(image.DownloadedThumbnailPath));
    }

    [Fact]
    public async Task CancelledRunLeavesSourcesUntouched()
    {
        var image = new Screenshot(Source("shot.png", Png));
        var (_, group) = Load(image);
        var before = SourcesSnapshot();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => group.RefreshThumbnailsAsync(Height, true, cts.Token));

        Assert.Equal(before, SourcesSnapshot());
        Assert.Empty(Directory.GetFiles(_groupFolder));
    }

    [Fact]
    public async Task MissingSourceIsSkippedAndTheRestOfTheGroupStillGetsThumbnails()
    {
        var missing = new Screenshot(Path.Combine(_sources, "gone.png"));
        var image = new Screenshot(Source("shot.png", Png));
        var (_, group) = Load(missing, image);

        Assert.True(await group.RefreshThumbnailsAsync(Height, false, CancellationToken.None));

        Assert.Null(missing.DownloadedThumbnailPath);
        Assert.True(File.Exists(image.DownloadedThumbnailPath));
    }

    [Fact]
    public async Task ThumbnailOutsideTheGameFolderIsRebuiltInsideIt()
    {
        var image = new Screenshot(Source("shot.png", Png)) { DownloadedThumbnailPath = Source("shot_thumb.jpg", [7]) };
        var (_, group) = Load(image);
        var before = SourcesSnapshot();

        Assert.True(await group.RefreshThumbnailsAsync(Height, false, CancellationToken.None));

        Assert.Equal(Path.Combine(_groupFolder, $"{image.Id}_thumb.jpg"), image.DownloadedThumbnailPath);
        Assert.True(File.Exists(image.DownloadedThumbnailPath));
        Assert.Equal(before, SourcesSnapshot());
    }

    [Fact]
    public async Task ThumbnailInsideTheGameFolderIsKept()
    {
        var image = new Screenshot(Source("shot.png", Png));
        var thumb = Path.Combine(_groupFolder, $"{image.Id}_thumb.jpg");
        File.WriteAllBytes(thumb, [7]);
        image.DownloadedThumbnailPath = thumb;
        var (_, group) = Load(image);

        Assert.False(await group.RefreshThumbnailsAsync(Height, false, CancellationToken.None));

        Assert.Equal(thumb, image.DownloadedThumbnailPath);
        Assert.Equal([7], File.ReadAllBytes(thumb));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SourceThatIsItsOwnThumbnailTargetIsNeverRewritten(bool replaceExisting, bool refreshAll)
    {
        var id = Guid.NewGuid();
        var source = Path.Combine(_groupFolder, $"{id}_thumb.jpg");
        File.WriteAllBytes(source, Png);
        var image = new Screenshot(source, "", id);
        var (groups, group) = Load(image);

        if (refreshAll)
        {
            await groups.RefreshAllThumbnailsAsync(Height, default, new FileDownloader(new HttpClient(new NoRequestsHandler())), CancellationToken.None);
        }
        else
        {
            await group.RefreshThumbnailsAsync(Height, replaceExisting, CancellationToken.None);
        }

        Assert.Equal(Png, File.ReadAllBytes(source));
    }

    [Theory]
    [InlineData("shot.PNG")]
    [InlineData("shot.JPG")]
    [InlineData("clip.MP4")]
    public async Task UpperCaseExtensionsGetThumbnails(string name)
    {
        var source = Path.Combine(_sources, name);
        if (name.EndsWith(".MP4"))
        {
            MakeVideo(source);
        }
        else
        {
            File.WriteAllBytes(source, Png);
        }

        var image = new Screenshot(source);
        var (_, group) = Load(image);

        Assert.True(await group.RefreshThumbnailsAsync(Height, false, CancellationToken.None));

        Assert.Equal(Path.Combine(_groupFolder, $"{image.Id}_thumb.jpg"), image.DownloadedThumbnailPath);
        Assert.True(File.Exists(image.DownloadedThumbnailPath));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    public async Task FailedVideoFrameExtractionLeavesNoThumbFile(int seconds)
    {
        var source = Path.Combine(_sources, "clip.mp4");
        if (seconds > 0)
        {
            MakeVideo(source, seconds);
        }
        else
        {
            File.WriteAllBytes(source, [1, 2, 3]);
        }

        var video = new Screenshot(source);

        await video.GenerateThumbnailAsync(_groupFolder, Height, true, CancellationToken.None);

        Assert.Null(video.DownloadedThumbnailPath);
        Assert.Empty(Directory.GetFiles(_groupFolder));
    }

    // Defaults to 6 s, so the thumbnail frame at 5 s exists; built with the ffmpeg.exe shipped next to the tests.
    private static void MakeVideo(string path, int seconds = 6)
    {
        var ffmpeg = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
        Assert.True(File.Exists(ffmpeg), $"ffmpeg.exe is missing from the test output folder ({ffmpeg})");
        var arguments = $"-loglevel error -f lavfi -i color=c=red:s=40x20:d={seconds} -pix_fmt yuv420p -y \"{path}\"";
        using var process = Process.Start(new ProcessStartInfo(ffmpeg, arguments) { CreateNoWindow = true, UseShellExecute = false });
        process.WaitForExit();
        Assert.True(File.Exists(path), "ffmpeg could not build the test video");
    }

    [Fact]
    public async Task CancelledTokenStopsTheLocalThumbnailWrite()
    {
        var image = new Screenshot(Source("shot.png", Png));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => image.GenerateThumbnailAsync(_groupFolder, Height, true, cts.Token));

        Assert.Empty(Directory.GetFiles(_groupFolder));
        Assert.Null(image.DownloadedThumbnailPath);
    }

    [Fact]
    public async Task RefreshWithNothingToBuildDoesNotRewriteTheGroupJson()
    {
        var (groups, group) = Load(new Screenshot(Source("notes.txt", [1])));
        group.FileName = Path.Combine(_groupFolder, "group.json");
        File.WriteAllBytes(group.FileName, [1]);

        Assert.False(await groups.RefreshAllThumbnailsAsync(Height, default, new FileDownloader(new HttpClient(new NoRequestsHandler())), CancellationToken.None));

        Assert.Equal([1], File.ReadAllBytes(group.FileName));
    }
}
