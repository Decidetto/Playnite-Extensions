using KNARZhelper.ScreenshotsCommon.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace ScreenshotUtilities.Test;

public class ScreenshotGroupsSavedDataTest : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ScreenshotGroupsSavedDataTest", Guid.NewGuid().ToString("N"));
    private readonly Guid _gameId = Guid.NewGuid();
    private readonly string _basePath;
    private readonly string _gameFolder;
    private readonly List<string> _loaded = [];

    public ScreenshotGroupsSavedDataTest()
    {
        _basePath = Path.Combine(_root, "data");
        _gameFolder = Path.Combine(_basePath, _gameId.ToString());
        Directory.CreateDirectory(_basePath);
    }

    public void Dispose() => Directory.Delete(_root, true);

    private string WriteJson(string name, string provider = "provider")
    {
        var folder = Path.Combine(_gameFolder, provider);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, "{}");
        return path;
    }

    private static ScreenshotGroup Group(int screenshots, bool ignored = false)
    {
        var group = new ScreenshotGroup { IgnoreGame = ignored };
        for (var i = 0; i < screenshots; i++)
        {
            group.Screenshots.Add(new Screenshot($"https://x/{i}.jpg"));
        }

        return group;
    }

    private bool Check(Func<FileInfo, ScreenshotGroup> load) =>
        ScreenshotGroups.SavedListsNoScreenshots(_basePath, _gameId, file =>
        {
            _loaded.Add(file.FullName);
            return load(file);
        });

    [Fact]
    public void MissingGameFolderGivesFalseAndIsNotCreated()
    {
        Assert.False(Check(_ => Group(0)));
        Assert.False(Directory.Exists(_gameFolder));
        Assert.Empty(_loaded);
    }

    [Fact]
    public void GameFolderWithoutJsonGivesFalse()
    {
        Directory.CreateDirectory(Path.Combine(_gameFolder, "provider"));
        File.WriteAllBytes(Path.Combine(_gameFolder, "provider", "thumb.jpg"), [1]);

        Assert.False(Check(_ => Group(0)));
        Assert.Empty(_loaded);
    }

    [Fact]
    public void AllGroupsEmptyIncludingAnIgnoredGroupGivesTrue()
    {
        var ignored = WriteJson("ignored.json", "a");
        WriteJson("empty.json", "b");

        Assert.True(Check(file => file.FullName == ignored ? Group(0, ignored: true) : Group(0)));
        Assert.Equal(2, _loaded.Count);
    }

    [Fact]
    public void GroupWithAScreenshotGivesFalseAndStopsLoading()
    {
        WriteJson("a.json");
        WriteJson("b.json");
        WriteJson("c.json");

        Assert.False(Check(_ => Group(1)));
        Assert.Single(_loaded);
    }

    [Fact]
    public void LoadThatThrowsGivesFalseWithoutThrowing()
    {
        WriteJson("a.json");

        Assert.False(Check(_ => throw new IOException("broken")));
    }

    [Fact]
    public void LoadThatReturnsNullGivesFalse()
    {
        WriteJson("a.json");

        Assert.False(Check(_ => null));
    }

    [Fact]
    public void JsonBehindAJunctionIsNotRead()
    {
        WriteJson("empty.json");
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "outside.json"), "{}");
        var junction = Path.Combine(_gameFolder, "junc");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{junction}\" \"{outside}\"") { CreateNoWindow = true, UseShellExecute = false }))
        {
            mklink.WaitForExit();
        }

        // xUnit 2 has no runtime skip: without a junction there is nothing to test.
        if (!Directory.Exists(junction))
        {
            return;
        }

        bool result;
        try
        {
            result = Check(file => file.Name == "outside.json" ? Group(1) : Group(0));
        }
        finally
        {
            // Removes only the link; Dispose's recursive delete can't handle junctions.
            Directory.Delete(junction);
        }

        Assert.True(result);
        Assert.DoesNotContain(_loaded, p => p.EndsWith("outside.json", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void GameFolderThatIsAJunctionGivesFalseWithoutReading()
    {
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "outside.json"), "{}");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{_gameFolder}\" \"{outside}\"") { CreateNoWindow = true, UseShellExecute = false }))
        {
            mklink.WaitForExit();
        }

        // xUnit 2 has no runtime skip: without a junction there is nothing to test.
        if (!Directory.Exists(_gameFolder))
        {
            return;
        }

        bool result;
        try
        {
            result = Check(_ => Group(0));
        }
        finally
        {
            // Removes only the link; Dispose's recursive delete can't handle junctions.
            Directory.Delete(_gameFolder);
        }

        Assert.False(result);
        Assert.Empty(_loaded);
    }

    [Fact]
    public void EmptyBasePathGivesFalseWithoutCreatingAnything()
    {
        Assert.False(ScreenshotGroups.SavedListsNoScreenshots(string.Empty, _gameId, file =>
        {
            _loaded.Add(file.FullName);
            return Group(0);
        }));
        Assert.Empty(_loaded);
        Assert.False(Directory.Exists(_gameId.ToString()));
    }

    [Fact]
    public void EmptyGameIdGivesFalseEvenWithAnEmptySavedList()
    {
        var folder = Path.Combine(_basePath, Guid.Empty.ToString());
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a.json"), "{}");

        Assert.False(ScreenshotGroups.SavedListsNoScreenshots(_basePath, Guid.Empty, file =>
        {
            _loaded.Add(file.FullName);
            return Group(0);
        }));
        Assert.Empty(_loaded);
    }

    [Fact]
    public void LoadingAGameWithoutSavedDataDoesNotCreateItsFolder()
    {
        var groups = new ScreenshotGroups();

        groups.CreateGroupsFromFiles(_basePath, _gameId, false);

        Assert.Empty(groups);
        Assert.False(Directory.Exists(_gameFolder));
    }

    [Fact]
    public void LoadingSkipsGroupsWithoutProviderOrProviderNameAndKeepsTheOthers()
    {
        var valid = WriteJson("valid.json", "a");
        var noProvider = WriteJson("no-provider.json", "b");
        var noName = WriteJson("no-name.json", "c");
        WriteJson("white-name.json", "d");
        var groups = new ScreenshotGroups();

        groups.CreateGroupsFromFiles(_basePath, _gameId, false, file =>
        {
            var group = Group(1);
            group.Name = file.Name;
            group.Provider = file.FullName == valid ? new ScreenshotProvider("Steam", Guid.NewGuid())
                : file.FullName == noProvider ? null
                : new ScreenshotProvider(file.FullName == noName ? string.Empty : "   ", Guid.NewGuid());
            return group;
        });

        Assert.Equal(["valid.json"], groups.Select(g => g.Name));
    }
}
