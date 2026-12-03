using Newtonsoft.Json;
using ScreenshotUtilities.Models;
using Xunit;

namespace ScreenshotUtilities.Test;

public class SettingsCompatibilityTest
{
    [Fact]
    public void OldSettingsWithDownloadOptionsStillLoad()
    {
        const string json = """
            {
              "DownloadFilter": [ { "Type": 1, "Name": "Favourites" } ],
              "ThumbnailHeight": 150,
              "ProviderSettings": {
                "Steam": { "DownloadAutomatically": true, "AlwaysCreateThumbnails": true, "DaysUntilRefresh": 7 }
              }
            }
            """;

        // Default settings, as Playnite's own serializer uses them.
        var settings = JsonConvert.DeserializeObject<Settings>(json);

        Assert.Equal(150, settings.ThumbnailHeight);
        Assert.Equal(7, settings.ProviderSettings["Steam"].DaysUntilRefresh);
    }
}
