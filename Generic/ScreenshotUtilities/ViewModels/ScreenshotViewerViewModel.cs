using KNARZhelper;
using KNARZhelper.FilesCommon;
using KNARZhelper.MetadataCommon.Enum;
using KNARZhelper.ScreenshotsCommon.Models;
using Playnite.SDK;
using Playnite.SDK.Models;
using ScreenshotUtilities.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace ScreenshotUtilities.ViewModels
{
    internal class ScreenshotViewerViewModel : ObservableObject
    {
        private static ScreenshotUtilities _plugin;
        private readonly bool _standaloneMode = false;
        private Guid _gameId = Guid.Empty;
        private ScreenshotGroup _selectedGroup;

        public ScreenshotViewerViewModel(ScreenshotUtilities plugin, Game game = null)
        {
            _plugin = plugin;

            if (game != null)
            {
                _standaloneMode = true;
                GameId = game.Id;
            }
        }

        public double AspectRatio => _plugin.Settings.Settings.AspectWidth / (float)_plugin.Settings.Settings.AspectHeight;

        public double ButtonHeight => _plugin.Settings.Settings.ThumbnailHeight + 10;

        public RelayCommand<object> CopyToClipboardCommand => new RelayCommand<object>(a => _ = CopyToClipboardAsync());

        public double DockPanelHeight => _plugin.Settings.Settings.ThumbnailHeight + 30;

        public Guid GameId
        {
            get => _gameId;
            set
            {
                SetValue(ref _gameId, value);

                LoadScreenshots();
            }
        }

        // The standalone window never shows stand-ins, nor does a theme-hosted control with the setting off.
        public bool IsLoading => !_standaloneMode && _plugin.Settings.Settings.DisplayViewerControl && _plugin.Settings.Settings.IsViewerControlLoading;

        public RelayCommand<object> OpenContainingFolderCommand => new RelayCommand<object>(a =>
        {
            if (SelectedGroup?.SelectedScreenshot?.CanBeOpened ?? false)
            {
                SelectedGroup.SelectedScreenshot.OpenContainingFolder();

                return;
            }

            SelectedGroup?.OpenContainingFolder();
        });

        public RelayCommand<object> OpenInAssociatedApplicationCommand => new RelayCommand<object>(a => SelectedGroup?.SelectedScreenshot?.OpenInAssociatedApplication());

        public RelayCommand<object> OpenInBrowserCommand => new RelayCommand<object>(a => SelectedGroup?.SelectedScreenshot?.OpenInBrowser());

        public RelayCommand<object> OpenInFullScreenCommand => new RelayCommand<object>(a =>
        {
            try
            {
                if (!(SelectedGroup?.Screenshots?.Count > 0) || SelectedGroup.SelectedScreenshot == null)
                {
                    return;
                }

                var window = FullScreenViewModel.GetWindow(_plugin, SelectedGroup);

                if (window == null)
                {
                    return;
                }

                window?.ShowDialog();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error opening screenshot in full screen");
            }
        });

        public ScreenshotGroups ScreenshotGroups => _plugin.Settings.Settings.CurrentScreenshotGroups is null ? new ScreenshotGroups() : _plugin.Settings.Settings.CurrentScreenshotGroups;

        public ScreenshotGroup SelectedGroup
        {
            get => _selectedGroup;
            set => SetValue(ref _selectedGroup, value);
        }

        public RelayCommand<object> SelectNextScreenshotCommand => new RelayCommand<object>(a => SelectedGroup?.SelectNextScreenshot());

        public RelayCommand<object> SelectPreviousScreenshotCommand => new RelayCommand<object>(a => SelectedGroup?.SelectPreviousScreenshot());

        public RelayCommand<object> SetAsBackgroundCommand => new RelayCommand<object>(a => SetAs(FieldType.Background));

        public RelayCommand<object> SetAsCoverCommand => new RelayCommand<object>(a => SetAs(FieldType.Cover));

        public RelayCommand<object> SetAsIconCommand => new RelayCommand<object>(a => SetAs(FieldType.Icon));

        public RelayCommand<object> SetAsLogoCommand => new RelayCommand<object>(a => SetAs(FieldType.Logo));

        public Visibility SetAsLogoVisibility
            => AddonInteractions.IsExtraMetadataLoaderInstalled()
                && SelectedGroup?.SelectedScreenshot != null
                && string.Equals(FileHelper.GetFileExtensionFromUrl(SelectedGroup.SelectedScreenshot.Path), ".png", StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;

        // The virtual screen width covers the widest possible strip; the panel clips the rest.
        public IEnumerable<int> StandIns => Enumerable.Range(0, StandInCount(SystemParameters.VirtualScreenWidth, ThumbnailHeight));

        public double StandInWidth => ThumbnailHeight * 16 / 9;

        public double ThumbnailHeight => _plugin.Settings.Settings.ThumbnailHeight;

        public static Window GetWindow(ScreenshotUtilities plugin, Game game)
        {
            try
            {
                var screenshotViewerView = new ScreenshotViewerControl(plugin, game)
                {
                    Padding = new Thickness(10)
                };

                var window = WindowHelper.CreateSizedWindow(
                    ResourceProvider.GetString("LOC_ScreenshotUtilities_ControlLabel"),
                    plugin.Settings.Settings.ViewerWindowWidth,
                    plugin.Settings.Settings.ViewerWindowHeight);

                window.Content = screenshotViewerView;
                window.Closing += OnWindowClosing;

                return window;
            }
            catch (Exception exception)
            {
                Log.Error(exception, "Error during initializing screenshot viewer", true);

                return null;
            }
        }

        public void LoadScreenshots()
        {
            ResetViewModel();
            OnPropertyChanged(nameof(IsLoading));

            if (!_plugin.Settings.Settings.IsViewerControlVisible && !_standaloneMode)
            {
                return;
            }

            if (ScreenshotGroups == null || (ScreenshotGroups.Count == 0) || !ScreenshotGroups[0].BasePath.Contains(_gameId.ToString()))
            {
                return;
            }

            OnPropertyChanged("ScreenshotGroups");

            SelectedGroup = ScreenshotGroups[0];
        }

        public void ResetViewModel() => SelectedGroup = null;

        // The + 4 is the 2 px margin on each side that real thumbnails have.
        internal static int StandInCount(double width, double thumbnailHeight)
            => width > 0 && thumbnailHeight > 0 && !double.IsInfinity(width) && !double.IsInfinity(thumbnailHeight)
                ? (int)Math.Min(Math.Ceiling(width / (thumbnailHeight * 16 / 9 + 4)), int.MaxValue)
                : 0;

        public async Task SetAs(FieldType type)
        {
            var screenshot = SelectedGroup?.SelectedScreenshot;

            if (screenshot is null || _gameId == default)
            {
                return;
            }

            try
            {
                var game = API.Instance.Database.Games.Get(GameId);

                if (!IsWebImage(screenshot))
                {
                    screenshot.SetAs(game, type);
                    return;
                }

                // Web images go through a temp file that is deleted right after Playnite copied it.
                await ScreenshotActions.WithTempFileAsync(screenshot.Path, FileDownloader.Instance(), FullResImageCache.TempFolder,
                    file => screenshot.SetAs(game, type, file), CancellationToken.None);
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Error setting screenshot {screenshot.Path} as {type}");
            }
        }

        // Same rule as the menu's visibility (CanBeCopied), so the two can't drift.
        private static bool IsWebImage(Screenshot screenshot) => screenshot.PathIsUrl && screenshot.CanBeCopied;

        private async Task CopyToClipboardAsync()
        {
            var screenshot = SelectedGroup?.SelectedScreenshot;

            if (screenshot is null)
            {
                return;
            }

            try
            {
                if (!IsWebImage(screenshot))
                {
                    screenshot.CopyToClipboard();
                    return;
                }

                // Fetched live and kept only as the clipboard bitmap, never as a file.
                var bytes = await FileDownloader.Instance().DownloadFileAsync(new Uri(screenshot.Path), CancellationToken.None);
                Clipboard.SetImage(ImageDecoding.FromBytes(bytes));
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Error copying screenshot {screenshot.Path} to the clipboard");
            }
        }

        private static void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (sender is Window window)
            {
                _plugin.Settings.Settings.ViewerWindowWidth = (int)window.Width;
                _plugin.Settings.Settings.ViewerWindowHeight = (int)window.Height;
                _plugin.SavePluginSettings(_plugin.Settings.Settings);
            }
        }
    }
}
