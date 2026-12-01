using KNARZhelper.FilesCommon;
using KNARZhelper.ScreenshotsCommon.Models;
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ScreenshotUtilities.Test;

public class ScreenshotGroupsCleanupTest : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ScreenshotGroupsCleanupTest", Guid.NewGuid().ToString("N"));
    private readonly Guid _gameId = Guid.NewGuid();
    private readonly string _basePath;
    private readonly string _groupFolder;
    private readonly string _outside;
    private int _requests;

    public ScreenshotGroupsCleanupTest()
    {
        _basePath = Path.Combine(_root, "data");
        _groupFolder = Path.Combine(_basePath, _gameId.ToString(), Guid.NewGuid().ToString());
        _outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(_groupFolder);
        Directory.CreateDirectory(_outside);
    }

    public void Dispose() => Directory.Delete(_root, true);

    private class FailingHandler(ScreenshotGroupsCleanupTest test) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref test._requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static string Write(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, [1]);
        return path;
    }

    private async Task<ScreenshotGroups> CleanUp(params Screenshot[] screenshots)
    {
        var groups = new ScreenshotGroups();
        groups.CreateGroupsFromFiles(_basePath, _gameId, false);

        var group = new ScreenshotGroup { BasePath = _groupFolder };
        foreach (var screenshot in screenshots)
        {
            group.Screenshots.Add(screenshot);
        }

        groups.Add(group);

        await groups.CacheThumbnailsAsync(10, new FileDownloader(new HttpClient(new FailingHandler(this))), CancellationToken.None);
        groups.DeleteOrphanedFiles();

        return groups;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyFullResAndTempFilesAreDeletedWhileThumbnailsAndJsonAreKept(bool thumbnailPathInOtherCase)
    {
        var screenshot = new Screenshot("https://x/full.jpg");
        var legacy = Write(_groupFolder, $"{screenshot.Id}.jpg");
        var thumb = Write(_groupFolder, $"{screenshot.Id}_thumb.jpg");
        var tmp = Write(_groupFolder, $"{screenshot.Id}_thumb.jpg.tmp");
        var json = Write(_groupFolder, "group.json");
        screenshot.DownloadedPath = legacy;
        screenshot.DownloadedThumbnailPath = thumbnailPathInOtherCase ? thumb.ToUpperInvariant() : thumb;

        await CleanUp(screenshot);

        Assert.Null(screenshot.DownloadedPath);
        Assert.False(File.Exists(legacy));
        Assert.False(File.Exists(tmp));
        Assert.True(File.Exists(thumb));
        Assert.True(File.Exists(json));
        Assert.Equal(0, _requests);
    }

    [Fact]
    public async Task PathsOutsideTheGameFolderAreNeitherDeletedNorKept()
    {
        var outsideFull = Write(_outside, "full.jpg");
        var outsideThumb = Write(_outside, "thumb.jpg");
        var insideFull = Write(_groupFolder, "full.jpg");
        var insideThumb = Write(_groupFolder, "thumb.jpg");
        var traversal = Path.Combine(_groupFolder, "..", "..", "..", "outside", "full.jpg");
        var screenshot = new Screenshot("https://x/full.jpg") { DownloadedPath = outsideFull, DownloadedThumbnailPath = outsideThumb };
        var other = new Screenshot("https://x/other.jpg") { DownloadedPath = traversal };

        await CleanUp(screenshot, other);

        Assert.True(File.Exists(outsideFull));
        Assert.True(File.Exists(outsideThumb));
        Assert.False(File.Exists(insideFull));
        Assert.False(File.Exists(insideThumb));
        Assert.Null(screenshot.DownloadedPath);
        Assert.Null(other.DownloadedPath);
    }

    [Fact]
    public async Task LocalSourceFileOutsideThePluginFolderIsUntouched()
    {
        var source = Write(_outside, "shot.png");

        await CleanUp(new Screenshot(source));

        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task CleanupNeverFollowsAJunctionOutOfTheGameFolder()
    {
        var victim = Write(_outside, "victim.jpg");
        var junction = Path.Combine(_groupFolder, "junc");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{junction}\" \"{_outside}\"") { CreateNoWindow = true, UseShellExecute = false }))
        {
            mklink.WaitForExit();
        }

        // xUnit 2 has no runtime skip: without a junction there is nothing to test.
        if (!Directory.Exists(junction))
        {
            return;
        }

        var legacy = Write(_groupFolder, "legacy.jpg");

        try
        {
            await CleanUp();
        }
        finally
        {
            // Removes only the link; Dispose's recursive delete can't handle junctions.
            Directory.Delete(junction);
        }

        Assert.True(File.Exists(victim));
        Assert.False(File.Exists(legacy));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UndeletableOrphanDoesNotStopTheOtherDeletes(bool locked)
    {
        var stuck = Write(_groupFolder, "a-stuck.jpg");
        var other = Write(_groupFolder, "b-other.jpg");

        if (locked)
        {
            using (new FileStream(stuck, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                await CleanUp();
            }
        }
        else
        {
            File.SetAttributes(stuck, FileAttributes.ReadOnly);
            try
            {
                await CleanUp();
            }
            finally
            {
                File.SetAttributes(stuck, FileAttributes.Normal);
            }
        }

        Assert.False(File.Exists(other));
    }

    [Theory]
    [InlineData("bad|path.jpg")]
    [InlineData(@"C:\a:b:c.jpg")]
    public void MalformedThumbnailPathDoesNotStopTheCleanupOfTheGame(string malformed)
    {
        var valid = new Screenshot("https://x/valid.jpg");
        var thumb = Write(_groupFolder, $"{valid.Id}_thumb.jpg");
        valid.DownloadedThumbnailPath = thumb;
        var orphan = Write(_groupFolder, "orphan.jpg");
        var groups = new ScreenshotGroups();
        groups.CreateGroupsFromFiles(_basePath, _gameId, false);
        groups.Add(new ScreenshotGroup
        {
            BasePath = _groupFolder,
            Screenshots = { new Screenshot("https://x/bad.jpg") { DownloadedThumbnailPath = malformed }, valid },
        });

        Assert.True(groups.DeleteOrphanedFiles());

        Assert.False(File.Exists(orphan));
        Assert.True(File.Exists(thumb));
    }

    [Fact]
    public void WithoutLoadedBasePathNothingIsDeleted()
    {
        var stray = Write(_groupFolder, "stray.jpg");
        var groups = new ScreenshotGroups { new ScreenshotGroup { BasePath = _groupFolder } };

        Assert.False(groups.DeleteOrphanedFiles());
        Assert.True(File.Exists(stray));
    }
}
