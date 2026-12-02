using KNARZhelper;
using KNARZhelper.Controls;
using KNARZhelper.ScreenshotsCommon;
using KNARZhelper.ScreenshotsCommon.Models;
using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using ScreenshotUtilities.Controls;
using ScreenshotUtilities.Models;
using ScreenshotUtilities.Views;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ScreenshotUtilities
{
    public class ScreenshotUtilities : GenericPlugin
    {
        private static readonly string _controlNameButton = "ButtonControl";
        private static readonly string _controlNameViewer = "ScreenshotViewerControl";
        private static readonly string _defaultGameMenuSection = ResourceProvider.GetString("LOCScreenshotUtilitiesName");
        private static readonly string _pluginSourceName = "ScreenshotUtilities";

        public ScreenshotUtilities(IPlayniteAPI api) : base(api)
        {
            Settings = new ScreenshotUtilitiesSettingsViewModel(this);
            Properties = new GenericPluginProperties
            {
                HasSettings = true
            };

            ResourceHelper.LoadIconFont(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location));

            JobRunner = new ScreenshotJobRunner(() => Settings.Settings.Debug);

            AddCustomElementSupport(new AddCustomElementSupportArgs
            {
                ElementList = new List<string> { _controlNameViewer, _controlNameButton },
                SourceName = _pluginSourceName
            });

            AddSettingsSupport(new AddSettingsSupportArgs
            {
                SourceName = _pluginSourceName,
                SettingsRoot = $"{nameof(Settings)}.{nameof(Settings.Settings)}"
            });

            var iconResourcesToAdd = new Dictionary<string, string>
            {
                { "suShowScreenshotsIcon", "\xef4b" },
                { "suIgnoreIcon", "\xefa9" },
                { "suRefreshIcon", "\xefd1" },
                { "suFetchIcon", "\xefbe" },
                { "suSearchIcon", "\xec82" }
            };

            PlayniteApi.Database.Games.ItemCollectionChanged += Games_ItemCollectionChanged;

            foreach (var iconResource in iconResourcesToAdd)
            {
                MiscHelper.AddTextIcoFontResource(iconResource.Key, iconResource.Value);
            }
        }

        public override Guid Id { get; } = Guid.Parse("485d682f-73e9-4d54-b16f-b8dd49e88f90");

        internal ScreenshotJobRunner JobRunner { get; }

        public bool ProvidersInitialized { get; set; } = false;

        public List<ButtonControl> ScreenshotButtonControls { get; set; } = new List<ButtonControl>();

        public List<ScreenshotProviderPlugin> ScreenshotProviders { get; set; } = new List<ScreenshotProviderPlugin>();

        public List<ScreenshotViewerControl> ScreenshotViewerControls { get; set; } = new List<ScreenshotViewerControl>();

        public ScreenshotUtilitiesSettingsViewModel Settings { get; set; }

        /// <summary>
        /// Shows the groups if their game is still open. Runs on the UI thread, so a selection
        /// change can't come between the check and the write.
        /// </summary>
        /// <param name="clearImageCache">True after rebuilt thumbnails, which keep their paths, so
        /// the image converter doesn't show the old bitmaps.</param>
        internal void ApplyGroups(Guid gameId, ScreenshotGroups groups, CancellationToken cancellationToken, bool clearImageCache = false)
            => API.Instance.MainView.UIDispatcher.Invoke(() =>
            {
                if (!JobRunner.IsOpen(gameId, cancellationToken))
                {
                    return;
                }

                if (clearImageCache)
                {
                    LocalFileImageConverter.ClearCachedImages();
                }

                Settings.Settings.CurrentScreenshotGroups = groups;
                Settings.Settings.IsViewerControlLoading = false;
                Settings.Settings.IsViewerControlVisible = Settings.Settings.DisplayViewerControl && groups.ScreenshotCount > 0;
                RefreshControls();
            });

        /// <summary>
        /// Ends loading and collapses the viewer control after a failed load of the open game, but
        /// only while it's still loading; an already shown display stays.
        /// </summary>
        internal void ApplyLoadFailure(Guid gameId, CancellationToken cancellationToken)
            => API.Instance.MainView.UIDispatcher.Invoke(() =>
            {
                if (!JobRunner.IsOpen(gameId, cancellationToken) || !Settings.Settings.IsViewerControlLoading)
                {
                    return;
                }

                Settings.Settings.IsViewerControlLoading = false;
                Settings.Settings.IsViewerControlVisible = false;
                RefreshControls();
            });

        /// <summary>
        /// Empties the display. UI thread only. The groups are emptied first, so a consumer notified
        /// by a flag never sees the previous game's groups.
        /// </summary>
        /// <param name="loading">True marks the open game as loading until the job applies; the viewer
        /// control shows stand-ins only when it's displayed.</param>
        internal void ClearDisplay(bool loading)
        {
            Settings.Settings.CurrentScreenshotGroups.Reset();
            Settings.Settings.IsViewerControlLoading = loading;
            Settings.Settings.IsViewerControlVisible = loading && Settings.Settings.DisplayViewerControl;
            Settings.Settings.IsButtonControlVisible = false;
            RefreshControls();
        }

        public override IEnumerable<GameMenuItem> GetGameMenuItems(GetGameMenuItemsArgs args)
        {
            if (!ProvidersInitialized)
            {
                ScreenshotActions.InitializeProviders(this);
            }

            var menuItems = new List<GameMenuItem>();

            if (ScreenshotProviders is null || ScreenshotProviders.Count == 0)
            {
                return menuItems;
            }

            var menuSection = ResourceProvider.GetString("LOCScreenshotUtilitiesName");

            var providers = new List<ScreenshotProvider>();

            if (Settings.Settings.CurrentScreenshotGroups?.ScreenshotCount > 0)
            {
                menuItems.Add(new GameMenuItem
                {
                    Description = ResourceProvider.GetString("LOCScreenshotUtilitiesMenuShowScreenshots"),
                    MenuSection = menuSection,
                    Icon = "suShowScreenshotsIcon",
                    Action = a => ScreenshotActions.OpenScreenshotViewer(args.Games.FirstOrDefault(), this)
                });

                menuItems.Add(new GameMenuItem
                {
                    Description = "-",
                    MenuSection = menuSection
                });
            }

            if (args.Games.Count == 1)
            {
                providers.AddRange(Settings.Settings.CurrentScreenshotGroups
                    .Select(g => g.Provider)
                    .Where(p => p != null)
                    .Distinct()
                    .OrderBy(p => Settings.Settings.ProviderSettings[p.Name].SortOrder)
                    .ThenBy(p => p.Name));
            }
            else
            {
                providers.AddRange(ScreenshotProviders
                    .Select(p => new ScreenshotProvider(p.ProviderName, p.Id))
                    .OrderBy(p => Settings.Settings.ProviderSettings[p.Name].SortOrder)
                    .ThenBy(p => p.Name));
            }

            menuItems.AddRange(GetRefreshMenuItems(args.Games));

            menuItems.AddRange(GetRefreshThumbnailsMenuItems(args.Games, providers));

            menuItems.AddRange(GetResetGameMenuItems(args.Games, providers));

            menuItems.AddRange(GetSearchMenuItems(args.Games.FirstOrDefault()));

            menuItems.AddRange(GetIgnoreMenuItems(args.Games));

            return menuItems;
        }

        public override Control GetGameViewControl(GetGameViewControlArgs args)
        {
            // The controls add themselves to the refresh lists while they are loaded.
            if (args.Name == _controlNameViewer)
            {
                return new ScreenshotViewerControl(this);
            }
            else if (args.Name == _controlNameButton)
            {
                return new ButtonControl(this);
            }

            return null;
        }

        public override IEnumerable<MainMenuItem> GetMainMenuItems(GetMainMenuItemsArgs args)
        {
            var menuItems = new List<MainMenuItem>();

            var games = PlayniteApi.Database.Games.ToList();

            var providers = ScreenshotProviders.Select(p => new ScreenshotProvider(p.ProviderName, p.Id))
                .OrderBy(p => Settings.Settings.ProviderSettings[p.Name].SortOrder)
                .ThenBy(p => p.Name)
                .ToList();

            menuItems.AddRange(GetResetMainMenuItems(games, providers));

            return menuItems;
        }

        public override ISettings GetSettings(bool firstRunSettings) => Settings;

        public override UserControl GetSettingsView(bool firstRunSettings) => new ScreenshotUtilitiesSettingsView();

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            base.OnApplicationStarted(args);

            // Leftover session files of a lightbox that couldn't delete them.
            FullResImageCache.EmptyTempFolder(FullResImageCache.TempFolder);
        }

        public override void OnGameSelected(OnGameSelectedEventArgs args)
        {
            try
            {
                if (Settings.Settings.Debug)
                {
                    Log.Debug("OnGameSelected triggered!");
                }

                base.OnGameSelected(args);

                // Several or no selected games count as "no open game".
                var game = args?.NewValue?.Count == 1 ? args.NewValue[0] : null;

                if (!JobRunner.SetOpenGame(game?.Id ?? Guid.Empty))
                {
                    return;
                }

                var stopwatch = Stopwatch.StartNew();
                var loading = game != null;

                try
                {
                    loading = loading && !ScreenshotGroups.SavedListsNoScreenshots(GetPluginUserDataPath(), game.Id);
                }
                catch (Exception)
                {
                    // Unknown shows stand-ins; the job reads the same path and reports the failure.
                }

                if (Settings.Settings.Debug)
                {
                    Log.Debug($"OnGameSelected: saved data read in {stopwatch.ElapsedMilliseconds} ms, loading: {loading}");
                }

                ClearDisplay(loading);

                if (game != null)
                {
                    JobRunner.EnqueueIfOpen(game.Id, token => ScreenshotActions.PrepareScreenshotsAsync(game, this, true, true, token, showSaved: true));
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ScreenshotUtilities: OnGameSelected error!");
            }
        }

        public override void OnGameStopped(OnGameStoppedEventArgs args)
        {
            base.OnGameStopped(args);

            ScreenshotActions.HandleGameStopped(this, args.Game);
        }

        public override void OnLibraryUpdated(OnLibraryUpdatedEventArgs args)
        {
            if (Settings.Settings.LastAutoLibUpdate == default)
            {
                Settings.Settings.LastAutoLibUpdate = DateTime.Now.AddMinutes(-10);
            }

            if (Settings.Settings.FetchForNewGames)
            {
                var games = PlayniteApi.Database.Games
                    .Where(x => x.Added != null && x.Added > Settings.Settings.LastAutoLibUpdate).ToList();

                ScreenshotActions.DoForAll(games, this, ActionModifierType.Initialize, onNewGames: true);
            }

            Settings.Settings.LastAutoLibUpdate = DateTime.Now;
            SavePluginSettings(Settings.Settings);
        }

        // UI thread only: called by ApplyGroups, ApplyLoadFailure and ClearDisplay.
        private void RefreshControls()
        {
            foreach (var control in ScreenshotViewerControls)
            {
                control.LoadScreenshots();
            }

            foreach (var control in ScreenshotButtonControls)
            {
                control.LoadButton();
            }
        }

        private void Games_ItemCollectionChanged(object sender, ItemCollectionChangedEventArgs<Game> e)
        {
            foreach (var game in e.RemovedItems)
            {
                ScreenshotHelper.RemoveScreenshots(game);
            }
        }

        private IEnumerable<GameMenuItem> GetIgnoreMenuItems(List<Game> games)
        {
            var providers = ScreenshotProviders
                .OrderBy(p => Settings.Settings.ProviderSettings[p.ProviderName].SortOrder)
                .ThenBy(p => p.ProviderName)
                .ToList();

            if (providers?.Count == 0)
            {
                yield break;
            }

            var menuCaption = ResourceProvider.GetString("LOCScreenshotUtilitiesMenuIgnoreFrom");
            var menuSection = _defaultGameMenuSection;
            var icon = "suIgnoreIcon";
            var captionPrefix = $"{menuCaption} ";

            if (providers.Count > 1)
            {
                menuSection = $"{_defaultGameMenuSection}|{menuCaption}...";
                icon = null;
                captionPrefix = string.Empty;

                yield return new GameMenuItem
                {
                    Description = ResourceProvider.GetString("LOCScreenshotUtilitiesMenuIgnoreGame"),
                    MenuSection = menuSection,
                    Icon = "suIgnoreIcon",
                    Action = a => ScreenshotActions.DoForAll(games, this, ActionModifierType.Ignore)
                };

                yield return new GameMenuItem
                {
                    Description = "-",
                    MenuSection = menuSection
                };
            }

            foreach (var provider in providers)
            {
                yield return new GameMenuItem
                {
                    Description = $"{captionPrefix}{provider.ProviderName}",
                    MenuSection = menuSection,
                    Icon = icon,
                    Action = a => ScreenshotActions.DoForAll(games, this, ActionModifierType.Ignore, provider.Id)
                };
            }
        }

        private IEnumerable<GameMenuItem> GetRefreshMenuItems(List<Game> games)
        {
            var providers = ScreenshotProviders
                .Where(p => p.SupportsAutomaticScreenshots)
                .OrderBy(p => Settings.Settings.ProviderSettings[p.ProviderName].SortOrder)
                .ThenBy(p => p.ProviderName)
                .ToList();

            if (providers?.Count == 0)
            {
                yield break;
            }

            var menuCaption = ResourceProvider.GetString("LOCScreenshotUtilitiesMenuRefreshFrom");
            var menuSection = _defaultGameMenuSection;
            var icon = "suFetchIcon";
            var captionPrefix = $"{menuCaption} ";

            if (providers.Count > 1)
            {
                menuSection = $"{_defaultGameMenuSection}|{menuCaption}...";
                icon = null;
                captionPrefix = string.Empty;

                yield return new GameMenuItem
                {
                    Description = ResourceProvider.GetString("LOCScreenshotUtilitiesMenuRefreshScreenshots"),
                    MenuSection = menuSection,
                    Icon = "suFetchIcon",
                    Action = a => ScreenshotActions.DoForAll(games, this, ActionModifierType.RefreshScreenshots)
                };

                yield return new GameMenuItem
                {
                    Description = "-",
                    MenuSection = menuSection
                };
            }

            foreach (var provider in providers)
            {
                yield return new GameMenuItem
                {
                    Description = $"{captionPrefix}{provider.ProviderName}",
                    MenuSection = menuSection,
                    Icon = icon,
                    Action = a => ScreenshotActions.DoForAll(games, this, ActionModifierType.RefreshScreenshots, provider.Id)
                };
            }
        }

        private IEnumerable<GameMenuItem> GetRefreshThumbnailsMenuItems(List<Game> games, List<ScreenshotProvider> providers)
        {
            if (providers?.Count == 0 || (games.Count < 2 && Settings.Settings.CurrentScreenshotGroups?.ScreenshotCount == 0))
            {
                yield break;
            }

            var menuRefresh = ResourceProvider.GetString("LOCScreenshotUtilitiesMenuRefreshThumbnailsFrom");
            var refreshMenuSection = _defaultGameMenuSection;
            var refreshIcon = "suRefreshIcon";
            var refreshPrefix = $"{menuRefresh} ";

            if (providers.Count > 1)
            {
                refreshMenuSection = $"{_defaultGameMenuSection}|{menuRefresh}...";
                refreshIcon = null;
                refreshPrefix = string.Empty;

                yield return new GameMenuItem
                {
                    Description = ResourceProvider.GetString("LOCScreenshotUtilitiesMenuRefreshThumbnails"),
                    MenuSection = refreshMenuSection,
                    Icon = "suRefreshIcon",
                    Action = a => ScreenshotActions.DoForAll(games, this, ActionModifierType.RefreshThumbnails)
                };

                yield return new GameMenuItem
                {
                    Description = "-",
                    MenuSection = refreshMenuSection
                };
            }

            foreach (var provider in providers)
            {
                yield return new GameMenuItem
                {
                    Description = $"{refreshPrefix}{provider.Name}",
                    MenuSection = refreshMenuSection,
                    Icon = refreshIcon,
                    Action = a => ScreenshotActions.DoForAll(games, this, ActionModifierType.RefreshThumbnails, provider.Id)
                };
            }
        }

        private IEnumerable<GameMenuItem> GetResetGameMenuItems(List<Game> games, List<ScreenshotProvider> providers)
        {
            if (providers?.Count == 0)
            {
                yield break;
            }

            var menuCaption = ResourceProvider.GetString("LOCScreenshotUtilitiesMenuResetFrom");
            var menuSection = _defaultGameMenuSection;
            var icon = "suRefreshIcon";
            var captionPrefix = $"{menuCaption} ";

            if (providers.Count > 1)
            {
                menuSection = $"{_defaultGameMenuSection}|{menuCaption}...";
                icon = null;
                captionPrefix = string.Empty;

                yield return new GameMenuItem
                {
                    Description = ResourceProvider.GetString("LOCScreenshotUtilitiesMenuResetScreenshots"),
                    MenuSection = menuSection,
                    Icon = "suRefreshIcon",
                    Action = a => ScreenshotActions.DoForAll(games, this, ActionModifierType.Reset)
                };

                yield return new GameMenuItem
                {
                    Description = "-",
                    MenuSection = menuSection
                };
            }

            foreach (var provider in providers)
            {
                yield return new GameMenuItem
                {
                    Description = $"{captionPrefix}{provider.Name}",
                    MenuSection = menuSection,
                    Icon = icon,
                    Action = a => ScreenshotActions.DoForAll(games, this, ActionModifierType.Reset, provider.Id)
                };
            }
        }

        private IEnumerable<MainMenuItem> GetResetMainMenuItems(List<Game> games, List<ScreenshotProvider> providers)
        {
            if (providers?.Count == 0)
            {
                yield break;
            }

            var menuCaption = ResourceProvider.GetString("LOCScreenshotUtilitiesMenuResetFromAll");
            var menuSection = $"@{_defaultGameMenuSection}";
            var icon = "suRefreshIcon";
            var captionPrefix = $"{menuCaption} ";

            if (providers.Count > 1)
            {
                menuSection = $"@{_defaultGameMenuSection}|{menuCaption}...";
                icon = null;
                captionPrefix = string.Empty;

                yield return new MainMenuItem
                {
                    Description = ResourceProvider.GetString("LOCScreenshotUtilitiesMenuResetScreenshotsAll"),
                    MenuSection = menuSection,
                    Icon = "suRefreshIcon",
                    Action = a => ScreenshotActions.DoForAll(games, this, ActionModifierType.Reset, default, true)
                };

                yield return new MainMenuItem
                {
                    Description = "-",
                    MenuSection = menuSection
                };
            }

            foreach (var provider in providers)
            {
                yield return new MainMenuItem
                {
                    Description = $"{captionPrefix}{provider.Name}",
                    MenuSection = menuSection,
                    Icon = icon,
                    Action = a => ScreenshotActions.DoForAll(games, this, ActionModifierType.Reset, provider.Id, true)
                };
            }
        }

        private IEnumerable<GameMenuItem> GetSearchMenuItems(Game game)
        {
            var providers = ScreenshotProviders
                .Where(p => p.SupportsScreenshotSearch)
                .OrderBy(p => Settings.Settings.ProviderSettings[p.ProviderName].SortOrder)
                .ThenBy(p => p.ProviderName)
                .ToList();

            if (providers?.Count == 0)
            {
                yield break;
            }

            var menuCaption = ResourceProvider.GetString("LOCScreenshotUtilitiesMenuSearchFrom");
            var menuSection = _defaultGameMenuSection;
            var icon = "suSearchIcon";
            var captionPrefix = $"{menuCaption} ";

            if (providers.Count > 1)
            {
                menuSection = $"{_defaultGameMenuSection}|{menuCaption}...";
                icon = null;
                captionPrefix = string.Empty;

                yield return new GameMenuItem
                {
                    Description = ResourceProvider.GetString("LOCScreenshotUtilitiesMenuSearchScreenshots"),
                    MenuSection = menuSection,
                    Icon = "suSearchIcon",
                    Action = a => ScreenshotActions.SearchScreenshots(game, this)
                };

                yield return new GameMenuItem
                {
                    Description = "-",
                    MenuSection = menuSection
                };
            }

            foreach (var provider in providers)
            {
                yield return new GameMenuItem
                {
                    Description = $"{captionPrefix}{provider.ProviderName}",
                    MenuSection = menuSection,
                    Icon = icon,
                    Action = a => ScreenshotActions.SearchScreenshots(game, this, provider.Id)
                };
            }
        }
    }
}
