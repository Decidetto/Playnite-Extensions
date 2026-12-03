using System.IO;
using System.Windows.Media.Imaging;

namespace ScreenshotUtilities
{
    internal static class ImageDecoding
    {
        /// <summary>
        /// Decodes encoded image bytes into a frozen bitmap that can be used on any thread.
        /// </summary>
        /// <exception cref="System.NotSupportedException">The bytes aren't an image WPF can decode.</exception>
        public static BitmapSource FromBytes(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }
    }
}
