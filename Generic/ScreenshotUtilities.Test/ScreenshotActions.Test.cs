using ImageMagick;
using KNARZhelper.FilesCommon;
using KNARZhelper.ScreenshotsCommon.Models;
using ScreenshotUtilities.Models;
using System;
using System.Collections.Generic;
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

    private static readonly Guid _steam = Guid.NewGuid();
    private static readonly Guid _local = Guid.NewGuid();

    private static ScreenshotGroup Group(string provider, Guid providerId, string name, int sortOrder, params Screenshot[] screenshots)
    {
        var group = new ScreenshotGroup { Name = name, Provider = new ScreenshotProvider(provider, providerId), SortOrder = sortOrder };
        foreach (var screenshot in screenshots)
        {
            group.Screenshots.Add(screenshot);
        }

        return group;
    }

    private static ScreenshotGroups Shown() =>
    [
        Group("Steam", _steam, "Steam", 1,
            new Screenshot("https://x/a.jpg") { DownloadedThumbnailPath = @"C:\t\a_thumb.jpg" },
            new Screenshot("https://x/b.jpg")),
        Group("Local", _local, "Folder", 2, new Screenshot(@"C:\s\c.png")),
    ];

    [Fact]
    public void SortGroupsUsesTheProviderSortOrderThenTheName()
    {
        var groups = new ScreenshotGroups
        {
            Group("Steam", _steam, "b", 0),
            Group("Local", _local, "z", 0),
            Group("Steam", _steam, "a", 0),
        };
        var settings = new Dictionary<string, ProviderSettings>
        {
            ["Steam"] = new() { SortOrder = 2 },
            ["Local"] = new() { SortOrder = 1 },
        };

        ScreenshotActions.SortGroups(groups, settings);

        Assert.Equal(["z", "a", "b"], groups.Select(g => g.Name));
        Assert.Equal([1, 2, 2], groups.Select(g => g.SortOrder));
    }

    [Fact]
    public void SortGroupsKeepsTheGroupSortOrderWhenTheProviderHasNoSettings()
    {
        var groups = new ScreenshotGroups
        {
            Group("Steam", _steam, "a", 3),
            Group("Gone", Guid.NewGuid(), "b", 1),
        };
        var settings = new Dictionary<string, ProviderSettings> { ["Steam"] = new() { SortOrder = 2 } };

        ScreenshotActions.SortGroups(groups, settings);

        Assert.Equal(["b", "a"], groups.Select(g => g.Name));
        Assert.Equal([1, 2], groups.Select(g => g.SortOrder));
    }

    [Fact]
    public void SortGroupsLeavesAnEmptyCollectionEmpty()
    {
        var groups = new ScreenshotGroups();

        ScreenshotActions.SortGroups(groups, new Dictionary<string, ProviderSettings>());

        Assert.Empty(groups);
    }

    [Theory]
    [InlineData("no dictionary")]
    [InlineData("null settings of a used provider")]
    [InlineData("null settings of an unused provider")]
    public void SortGroupsWithoutProviderSettingsKeepsTheGroupSortOrder(string settingsCase)
    {
        var groups = new ScreenshotGroups
        {
            Group("Steam", _steam, "a", 3),
            Group("Local", _local, "b", 1),
        };
        var settings = settingsCase switch
        {
            "null settings of a used provider" => new Dictionary<string, ProviderSettings> { ["Steam"] = null },
            "null settings of an unused provider" => new Dictionary<string, ProviderSettings> { ["Gone"] = null, ["Steam"] = new() { SortOrder = 3 } },
            _ => null,
        };

        ScreenshotActions.SortGroups(groups, settings);

        Assert.Equal(["b", "a"], groups.Select(g => g.Name));
    }

    [Fact]
    public void SortGroupsKeepsAGroupWithoutProvider()
    {
        var groups = new ScreenshotGroups
        {
            Group("Steam", _steam, "a", 2),
            new ScreenshotGroup("No screenshots found") { SortOrder = 1 },
        };

        ScreenshotActions.SortGroups(groups, new Dictionary<string, ProviderSettings> { ["Steam"] = new() { SortOrder = 2 } });

        Assert.Equal(["No screenshots found", "a"], groups.Select(g => g.Name));
    }

    [Fact]
    public void MenuProvidersOrdersKnownProvidersBySortOrderThenName()
    {
        var steam = new ScreenshotProvider("Steam", _steam);
        var local = new ScreenshotProvider("Local", _local);
        var groups = new ScreenshotGroups
        {
            new ScreenshotGroup { Name = "a", Provider = steam },
            new ScreenshotGroup { Name = "b", Provider = local },
            new ScreenshotGroup { Name = "c", Provider = steam },
            new ScreenshotGroup("No screenshots found"),
        };
        var settings = new Dictionary<string, ProviderSettings>
        {
            ["Steam"] = new() { SortOrder = 1 },
            ["Local"] = new() { SortOrder = 2 },
        };

        var providers = ScreenshotActions.MenuProviders(groups, settings);

        Assert.Equal(["Steam", "Local"], providers.Select(p => p.Name));
    }

    [Theory]
    [InlineData("unknown name")]
    [InlineData("null settings")]
    public void MenuProvidersPutsProvidersWithoutSettingsAfterTheKnownOnesThenByName(string settingsCase)
    {
        var groups = new ScreenshotGroups
        {
            Group("Zeta", Guid.NewGuid(), "a", 0),
            Group("Steam", _steam, "b", 0),
            Group("Alpha", Guid.NewGuid(), "c", 0),
            Group("Local", _local, "d", 0),
        };
        var settings = new Dictionary<string, ProviderSettings>
        {
            ["Steam"] = new() { SortOrder = 2 },
            ["Local"] = new() { SortOrder = 1 },
        };
        if (settingsCase == "null settings")
        {
            settings["Zeta"] = null;
            settings["Alpha"] = null;
        }

        var providers = ScreenshotActions.MenuProviders(groups, settings);

        Assert.Equal(["Local", "Steam", "Alpha", "Zeta"], providers.Select(p => p.Name));
    }

    [Fact]
    public void MenuProvidersWithoutADictionaryOrdersByName()
    {
        var groups = new ScreenshotGroups
        {
            Group("Steam", _steam, "a", 0),
            Group("Local", _local, "b", 0),
        };

        var providers = ScreenshotActions.MenuProviders(groups, null);

        Assert.Equal(["Local", "Steam"], providers.Select(p => p.Name));
    }

    [Fact]
    public void MenuProvidersToleratesAProviderWithoutName()
    {
        var groups = new ScreenshotGroups
        {
            Group(null, Guid.NewGuid(), "a", 0),
            Group("Steam", _steam, "b", 0),
        };

        var providers = ScreenshotActions.MenuProviders(groups, new Dictionary<string, ProviderSettings> { ["Steam"] = new() { SortOrder = 1 } });

        Assert.Equal(["Steam", null], providers.Select(p => p.Name));
    }

    [Fact]
    public void MenuProvidersListsAProviderOnceWhenItsGroupsCarryDifferentInstances()
    {
        var groups = new ScreenshotGroups
        {
            Group("Steam", _steam, "a", 0),
            Group("Steam", _steam, "b", 0),
        };

        var providers = ScreenshotActions.MenuProviders(groups, null);

        Assert.Equal([_steam], providers.Select(p => p.Id));
    }

    [Fact]
    public void MenuProvidersKeepsProvidersWithTheSameNameButDifferentIds()
    {
        var other = Guid.NewGuid();
        var groups = new ScreenshotGroups
        {
            Group("Steam", _steam, "a", 0),
            Group("Steam", other, "b", 0),
        };

        var providers = ScreenshotActions.MenuProviders(groups, null);

        Assert.Equal(2, providers.Count);
        Assert.Contains(providers, p => p.Id == _steam);
        Assert.Contains(providers, p => p.Id == other);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MenuProvidersKeepsTheInstanceWhoseNameHasSettingsWhenInstancesShareAnId(bool staleNameFirst)
    {
        var alpha = Guid.NewGuid();
        var stale = Group("Steam (old)", _steam, "a", 0);
        var current = Group("Steam", _steam, "b", 0);
        var groups = new ScreenshotGroups
        {
            staleNameFirst ? stale : current,
            staleNameFirst ? current : stale,
            Group("Alpha", alpha, "c", 0),
        };
        var settings = new Dictionary<string, ProviderSettings>
        {
            ["Steam"] = new() { SortOrder = 1 },
            ["Alpha"] = new() { SortOrder = 2 },
        };

        var providers = ScreenshotActions.MenuProviders(groups, settings);

        Assert.Equal(["Steam", "Alpha"], providers.Select(p => p.Name));
    }

    [Fact]
    public void MenuProvidersKeepsTheFirstInstanceWhenNoNameOfAnIdHasSettings()
    {
        var groups = new ScreenshotGroups
        {
            Group("Steam (old)", _steam, "a", 0),
            Group("Steam", _steam, "b", 0),
        };

        var providers = ScreenshotActions.MenuProviders(groups, new Dictionary<string, ProviderSettings>());

        Assert.Equal(["Steam (old)"], providers.Select(p => p.Name));
    }

    [Fact]
    public void MenuProvidersOfNoGroupsIsEmpty()
    {
        Assert.Empty(ScreenshotActions.MenuProviders(null, new Dictionary<string, ProviderSettings>()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GroupsOfProviderToleratesAGroupWithoutProvider(bool allProviders)
    {
        var groups = new ScreenshotGroups
        {
            new ScreenshotGroup("No screenshots found"),
            Group("Steam", _steam, "a", 0),
            Group("Local", _local, "b", 0),
        };

        var names = groups.GroupsOfProvider(allProviders ? default : _steam).Select(g => g.Name);

        Assert.Equal(allProviders ? new[] { "No screenshots found", "a", "b" } : new[] { "a" }, names);
    }

    [Fact]
    public void SameDisplayIsTrueForAnEqualCopy() => Assert.True(ScreenshotActions.SameDisplay(Shown(), Shown()));

    [Fact]
    public void SameDisplayIsTrueForTwoEmptyResults() => Assert.True(ScreenshotActions.SameDisplay([], []));

    [Fact]
    public void SameDisplayIgnoresFieldsNothingDisplays()
    {
        var result = Shown();
        result[0].SortOrder = 9;
        result[0].Description = "Other group description";
        result[0].Screenshots[0].Description = "Other description";
        result[0].Screenshots[0].ThumbnailPath = "https://x/other_thumb.jpg";
        // Promoshot (the default) to Screenshot: still a picture, not a video.
        result[0].Screenshots[1].Type = MediaType.Screenshot;

        Assert.True(ScreenshotActions.SameDisplay(Shown(), result));
    }

    [Theory]
    [InlineData("provider id")]
    [InlineData("group name")]
    [InlineData("group name case")]
    [InlineData("screenshot added")]
    [InlineData("screenshot removed")]
    [InlineData("screenshot path")]
    [InlineData("thumbnail cached")]
    [InlineData("thumbnail changed")]
    [InlineData("screenshots reordered")]
    [InlineData("groups reordered")]
    [InlineData("group added")]
    [InlineData("group removed")]
    [InlineData("null provider")]
    [InlineData("provider name")]
    [InlineData("screenshot name")]
    [InlineData("screenshot becomes a video")]
    public void SameDisplayIsFalseWhenTheResultDiffers(string change)
    {
        var result = Shown();
        var steam = result[0];

        switch (change)
        {
            case "provider id": steam.Provider.Id = Guid.NewGuid(); break;
            case "group name": steam.Name = "Other"; break;
            case "group name case": steam.Name = "steam"; break;
            case "screenshot added": steam.Screenshots.Add(new Screenshot("https://x/d.jpg")); break;
            case "screenshot removed": steam.Screenshots.RemoveAt(1); break;
            case "screenshot path": steam.Screenshots[1].Path = "https://x/B.jpg"; break;
            case "thumbnail cached": steam.Screenshots[1].DownloadedThumbnailPath = @"C:\t\b_thumb.jpg"; break;
            case "thumbnail changed": steam.Screenshots[0].DownloadedThumbnailPath = @"C:\t\a2_thumb.jpg"; break;
            case "screenshots reordered": steam.Screenshots.Move(0, 1); break;
            case "groups reordered": result.Move(0, 1); break;
            case "group added": result.Add(Group("Local", _local, "Other folder", 2)); break;
            case "group removed": result.RemoveAt(1); break;
            case "null provider": steam.Provider = null; break;
            case "provider name": steam.Provider.Name = "Renamed provider"; break;
            case "screenshot name": steam.Screenshots[0].Name = "Renamed screenshot"; break;
            case "screenshot becomes a video": result[1].Screenshots[0].Type = MediaType.PromoVideo; break;
        }

        Assert.False(ScreenshotActions.SameDisplay(Shown(), result));
        Assert.False(ScreenshotActions.SameDisplay(result, Shown()));
    }

    [Fact]
    public void SameDisplayIsFalseWhenEitherSideIsNull()
    {
        Assert.False(ScreenshotActions.SameDisplay(null, Shown()));
        Assert.False(ScreenshotActions.SameDisplay(Shown(), null));
        Assert.False(ScreenshotActions.SameDisplay(null, null));
    }
}
