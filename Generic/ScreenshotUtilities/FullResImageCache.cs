using KNARZhelper;
using KNARZhelper.FilesCommon;
using KNARZhelper.ScreenshotsCommon.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenshotUtilities
{
    /// <summary>
    /// Holds the compressed full-res bytes of the web images and the session files of the web
    /// videos shown in one lightbox session.
    /// Not thread-safe: every member is called from the UI thread.
    /// </summary>
    internal sealed class FullResImageCache : IDisposable
    {
        /// <summary>
        /// The only temp folder the plugin writes; emptied at startup.
        /// </summary>
        internal static readonly string TempFolder = Path.Combine(Path.GetTempPath(), "ScreenshotUtilities");

        private readonly CancellationTokenSource _cancellation = new CancellationTokenSource();
        private readonly FileDownloader _downloader;
        // Keyed by URL: ids aren't guaranteed unique, and one URL is one set of bytes.
        private readonly Dictionary<string, Task<byte[]>> _images = new Dictionary<string, Task<byte[]>>();
        private readonly string _tempFolder;
        private readonly Dictionary<string, Task<string>> _videoFiles = new Dictionary<string, Task<string>>();
        private readonly Dictionary<string, Task<string>> _videos = new Dictionary<string, Task<string>>();

        public FullResImageCache(FileDownloader downloader, string tempFolder)
        {
            _downloader = downloader;
            _tempFolder = tempFolder;
        }

        /// <summary>
        /// Deletes every file in <paramref name="folder"/>. A file that can't be deleted is logged
        /// and skipped.
        /// </summary>
        internal static void EmptyTempFolder(string folder)
        {
            try
            {
                if (!Directory.Exists(folder))
                {
                    return;
                }

                foreach (var file in Directory.GetFiles(folder))
                {
                    DeleteFile(file);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Error emptying temp folder {folder}");
            }
        }

        /// <summary>
        /// Returns the running or finished fetch of the screenshot, or starts one. A failed or
        /// cancelled fetch is replaced, so a revisit retries.
        /// </summary>
        public Task<byte[]> GetBytesAsync(Screenshot screenshot) =>
            GetOrStart(_images, screenshot, () => _downloader.DownloadFileAsync(new Uri(screenshot.Path), _cancellation.Token));

        /// <summary>
        /// Returns the session file of the web video, downloading it on the first visit. A failed
        /// or cancelled download is replaced, so a revisit retries.
        /// </summary>
        public Task<string> GetVideoFileAsync(Screenshot screenshot) => GetOrStart(_videos, screenshot, () =>
        {
            Directory.CreateDirectory(_tempFolder);
            var path = Path.Combine(_tempFolder, $"{Guid.NewGuid()}{FileHelper.GetFileExtensionFromUrl(screenshot.Path)}");
            var download = DownloadVideoAsync(new Uri(screenshot.Path), path);
            _videoFiles[path] = download;
            return download;
        });

        /// <summary>
        /// Starts fetching the previous and next web image of <paramref name="index"/>, wrapping
        /// around like the lightbox navigation. Videos are never prefetched.
        /// </summary>
        public void Prefetch(IReadOnlyList<Screenshot> screenshots, int index)
        {
            if (screenshots.Count < 2)
            {
                return;
            }

            foreach (var neighbour in new[] { (index - 1 + screenshots.Count) % screenshots.Count, (index + 1) % screenshots.Count })
            {
                var screenshot = screenshots[neighbour];

                if (screenshot.PathIsUrl && screenshot.VideoPath == null)
                {
                    _ = GetBytesAsync(screenshot);
                }
            }
        }

        /// <summary>
        /// Cancels the running fetches, drops every cached image and deletes the session video
        /// files. The caller releases the files first (MediaElement); a failed delete is logged and
        /// left to the startup sweep. A download still running deletes its own file when it
        /// unwinds.
        /// </summary>
        public void Dispose()
        {
            // Not disposed: fetches still unwinding may touch the token (same as ScreenshotJobRunner).
            _cancellation.Cancel();
            _images.Clear();
            _videos.Clear();

            foreach (var videoFile in _videoFiles)
            {
                if (videoFile.Value.Status == TaskStatus.RanToCompletion)
                {
                    DeleteFile(videoFile.Key);
                }
            }

            _videoFiles.Clear();
        }

        /// <summary>
        /// Deletes the file; a failure is logged, not thrown.
        /// </summary>
        internal static void DeleteFile(string file)
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Error deleting temp file {file}");
            }
        }

        private Task<T> GetOrStart<T>(Dictionary<string, Task<T>> tasks, Screenshot screenshot, Func<Task<T>> start)
        {
            if (tasks.TryGetValue(screenshot.Path, out var task) && !task.IsFaulted && !task.IsCanceled)
            {
                return task;
            }

            task = start();
            // Observes the exception, so a prefetch nobody awaits isn't an unobserved task exception.
            task.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            tasks[screenshot.Path] = task;
            return task;
        }

        private async Task<string> DownloadVideoAsync(Uri uri, string path)
        {
            await _downloader.DownloadToFileAsync(uri, path, _cancellation.Token);

            // A download that finished just as the lightbox closed must not outlive the session.
            if (_cancellation.IsCancellationRequested)
            {
                DeleteFile(path);
                throw new OperationCanceledException(_cancellation.Token);
            }

            return path;
        }
    }
}
