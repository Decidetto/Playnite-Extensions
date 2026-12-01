using ImageMagick;
using KNARZhelper.ScreenshotsCommon.Models;
using Xunit;

namespace ScreenshotUtilities.Test;

public class TestHostTest
{
    [Fact]
    public void PluginAssemblyLoadsInX86Host()
    {
        Assert.False(System.Environment.Is64BitProcess);
        Assert.Equal("ScreenshotUtilities", typeof(global::ScreenshotUtilities.ScreenshotUtilities).Assembly.GetName().Name);
    }

    [Fact]
    public void LinkedScreenshotRecognisesUrlPath()
    {
        Assert.True(new Screenshot("https://x/a.jpg").PathIsUrl);
    }

    [Fact]
    public void MagickCreatesImageOfRequestedSize()
    {
        using var image = new MagickImage(MagickColors.Red, 2, 3);

        Assert.Equal(2u, image.Width);
        Assert.Equal(3u, image.Height);
    }
}
