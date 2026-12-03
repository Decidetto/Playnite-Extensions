using KNARZhelper;
using KNARZhelper.FilesCommon;
using KNARZhelper.ScreenshotsCommon.Models;
using Playnite.SDK;
using ScreenshotUtilities.Views;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;

namespace ScreenshotUtilities.ViewModels
{
    internal class FullScreenViewModel : ObservableObject
    {
        private static ScreenshotUtilities _plugin;
        private readonly FullResImageCache _cache;
        private bool _closed;
        private BitmapSource _currentImage;
        private string _currentVideoFile;
        private string _errorMessage;
        private bool _isLoading;
        private ScreenshotGroup _selectedGroup;

        public FullScreenViewModel(ScreenshotUtilities plugin, ScreenshotGroup selectedGroup, FileDownloader downloader, string tempFolder)
        {
            _plugin = plugin;
            _cache = new FullResImageCache(downloader, tempFolder);
            SelectedGroup = selectedGroup;
            selectedGroup.PropertyChanged += SelectedGroup_PropertyChanged;
            CurrentLoad = ShowSelectedAsync();
        }

        /// <summary>
        /// The image shown for a web screenshot: its thumbnail, then the full-res image. The only
        /// decoded full-res bitmap the lightbox holds.
        /// </summary>
        public BitmapSource CurrentImage
        {
            get => _currentImage;
            private set => SetValue(ref _currentImage, value);
        }

        /// <summary>
        /// The session file the lightbox plays for a web video, once it is downloaded.
        /// </summary>
        public string CurrentVideoFile
        {
            get => _currentVideoFile;
            private set => SetValue(ref _currentVideoFile, value);
        }

        /// <summary>
        /// The load of the selected screenshot; it never throws.
        /// </summary>
        internal Task CurrentLoad { get; private set; }

        public string ErrorMessage
        {
            get => _errorMessage;
            private set => SetValue(ref _errorMessage, value);
        }

        public bool IsLoading
        {
            get => _isLoading;
            private set => SetValue(ref _isLoading, value);
        }

        public ScreenshotGroup SelectedGroup
        {
            get => _selectedGroup;
            set => SetValue(ref _selectedGroup, value);
        }

        public RelayCommand<object> SelectNextScreenshotCommand => new RelayCommand<object>(a => SelectedGroup?.SelectNextScreenshot());

        public RelayCommand<object> SelectPreviousScreenshotCommand => new RelayCommand<object>(a => SelectedGroup?.SelectPreviousScreenshot());

        public static Window GetWindow(ScreenshotUtilities plugin, ScreenshotGroup selectedGroup)
        {
            try
            {
                var window = WindowHelper.CreateFullScreenWindow();
                var view = new FullScreenView(plugin, selectedGroup);

                window.Content = view;
                window.Closed += (sender, e) => view.Close();

                return window;
            }
            catch (Exception exception)
            {
                Log.Error(exception, "Error during initializing full screen view", true);

                return null;
            }
        }

        /// <summary>
        /// Cancels the running fetches, releases every full-res image and deletes the session video
        /// files. The view closes its player before calling this.
        /// </summary>
        public void Close()
        {
            _closed = true;
            SelectedGroup.PropertyChanged -= SelectedGroup_PropertyChanged;
            _cache.Dispose();
            CurrentImage = null;
            CurrentVideoFile = null;
            IsLoading = false;
        }

        /// <summary>
        /// Called when the player can't play <paramref name="source"/>: always logs it. Only a failure
        /// of the shown web video's session file shows the load error over its thumbnail; a local
        /// video or a source the lightbox already left gets no UI.
        /// </summary>
        public void VideoFailed(Uri source, Exception error)
        {
            // The player may report a failure without an exception, and Log.Error rejects null.
            Log.Error(error ?? new InvalidOperationException("The player gave no error details."), $"Error playing media {source}");

            // Both sides go through Uri, so they compare in the same canonical spelling.
            if (_closed || source?.IsAbsoluteUri != true || !Uri.TryCreate(CurrentVideoFile, UriKind.Absolute, out var current)
                || !string.Equals(current.LocalPath, source.LocalPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            CurrentImage = LoadThumbnail(SelectedGroup.SelectedScreenshot);
            ErrorMessage = ResourceProvider.GetString("LOCScreenshotUtilitiesLightboxLoadError");
            IsLoading = false;
        }

        private static BitmapSource LoadThumbnail(Screenshot screenshot)
        {
            if (string.IsNullOrEmpty(screenshot.DisplayThumbnail))
            {
                return null;
            }

            try
            {
                return ImageDecoding.FromBytes(File.ReadAllBytes(screenshot.DisplayThumbnail));
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Error loading thumbnail {screenshot.DisplayThumbnail}");
                return null;
            }
        }

        private bool IsShowing(Screenshot screenshot) => !_closed && SelectedGroup.SelectedScreenshot == screenshot;

        private void SelectedGroup_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ScreenshotGroup.SelectedScreenshot))
            {
                CurrentLoad = ShowSelectedAsync();
            }
        }

        private async Task ShowSelectedAsync()
        {
            var screenshot = SelectedGroup.SelectedScreenshot;
            ErrorMessage = null;
            IsLoading = false;
            CurrentVideoFile = null;
            CurrentImage = screenshot?.PathIsUrl == true ? LoadThumbnail(screenshot) : null;

            // Local screenshots bind their file.
            if (screenshot?.PathIsUrl != true)
            {
                return;
            }

            IsLoading = true;

            try
            {
                if (screenshot.VideoPath != null)
                {
                    var file = await _cache.GetVideoFileAsync(screenshot);

                    if (IsShowing(screenshot))
                    {
                        CurrentVideoFile = file;
                        CurrentImage = null;
                        IsLoading = false;
                    }

                    return;
                }

                // The selected fetch starts first, so a neighbour's prefetch can never stand in for it.
                var fetch = _cache.GetBytesAsync(screenshot);
                _cache.Prefetch(SelectedGroup.Screenshots, SelectedGroup.Screenshots.IndexOf(screenshot));

                var bytes = await fetch;

                if (!IsShowing(screenshot))
                {
                    return;
                }

                var image = await Task.Run(() => ImageDecoding.FromBytes(bytes));

                if (IsShowing(screenshot))
                {
                    CurrentImage = image;
                    IsLoading = false;
                }
            }
            catch (OperationCanceledException) when (_closed)
            {
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Error loading full-res media {screenshot.Path}");

                if (IsShowing(screenshot))
                {
                    ErrorMessage = ResourceProvider.GetString("LOCScreenshotUtilitiesLightboxLoadError");
                    IsLoading = false;
                }
            }
        }
    }
}
