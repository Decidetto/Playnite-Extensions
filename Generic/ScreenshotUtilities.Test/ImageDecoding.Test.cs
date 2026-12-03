using ImageMagick;
using System;
using System.Text;
using Xunit;

namespace ScreenshotUtilities.Test;

public class ImageDecodingTest
{
    [Fact]
    public void BytesBecomeAFrozenBitmapOfTheRightSize()
    {
        var bitmap = ImageDecoding.FromBytes(new MagickImage(MagickColors.Red, 40, 20).ToByteArray(MagickFormat.Png));

        Assert.True(bitmap.IsFrozen);
        Assert.Equal(40, bitmap.PixelWidth);
        Assert.Equal(20, bitmap.PixelHeight);
    }

    [Fact]
    public void InvalidBytesThrow() =>
        Assert.ThrowsAny<Exception>(() => ImageDecoding.FromBytes(Encoding.UTF8.GetBytes("<html>not an image</html>")));
}
