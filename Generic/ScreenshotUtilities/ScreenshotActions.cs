using KNARZhelper;
using KNARZhelper.Controls;
using KNARZhelper.FilesCommon;
using KNARZhelper.MetadataCommon.DatabaseObjectTypes;
using KNARZhelper.ScreenshotsCommon;
using KNARZhelper.ScreenshotsCommon.Models;
using Playnite.SDK;
using Playnite.SDK.Models;
using ScreenshotUtilities.Models;
using ScreenshotUtilities.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;

namespace ScreenshotUtilities
{
    public enum ActionModifierType
    {
        None,
        RefreshScreenshots,
        RefreshThumbnails,
        Reset,
        Ignore,
        Initialize
    }

    internal static class ScreenshotActions
    {
        internal static void DoForAll(List<Game> games, ScreenshotUtilities plugin,
            ActionModifierType actionModifier = ActionModifierType.None, Guid providerId = default, bool completeLibrary = false, bool onNewGames = false)
        {
            if (games == null || games.Count == 0)
            {
                return;
            }

            if (games.Count == 1)
            {
                var game = games[0];

                switch (actionModifier)
                {
                    case ActionModifierType.RefreshScreenshots:
                        RunForGame(game, plugin, token => GetScreenshotsAsync(game, plugin, true, providerId, token));
                        break;

                    case ActionModifierType.RefreshThumbnails:
                        RunForGame(game, plugin, token => RefreshThumbnailsAsync(game, plugin, providerId, token), clearImageCache: true);
                        break;

                    case ActionModifierType.Reset:
                        if (API.Instance.Dialogs.ShowMessage(
                                ResourceProvider.GetString("LOCScreenshotUtilitiesDialogResetScreenshots"), string.Empty,
                                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                        {
                            RunForGame(game, plugin, token => Task.FromResult(ResetScreenshots(game, providerId)));
                        }

                        break;

                    case ActionModifierType.Ignore:
                        RunForGame(game, plugin, token =>
                        {
                            SetGameToIgnore(game, plugin, providerId, token);
                            return Task.CompletedTask;
                        });
                        break;

                    case ActionModifierType.Initialize:
                        RunForGame(game, plugin, token => Task.CompletedTask);
                        break;
                }

                return;
            }

            var gamesAffected = 0;

            Cursor.Current = Cursors.WaitCursor;
            try
            {
                var progressMessage = string.Empty;
                var resultMessage = string.Empty;

                switch (actionModifier)
                {
                    case ActionModifierType.RefreshScreenshots:
                        progressMessage = ResourceProvider.GetString("LOCScreenshotUtilitiesProgressRefreshScreenshots");
                        resultMessage = "LOCScreenshotUtilitiesResultRefreshScreenshots";
                        break;

                    case ActionModifierType.RefreshThumbnails:
                        progressMessage = ResourceProvider.GetString("LOCScreenshotUtilitiesProgressRefreshThumbnails");
                        resultMessage = "LOCScreenshotUtilitiesResultRefreshThumbnails";
                        break;

                    case ActionModifierType.Reset:
                        progressMessage = ResourceProvider.GetString("LOCScreenshotUtilitiesProgressReset");
                        resultMessage = "LOCScreenshotUtilitiesResultReset";

                        var warningMessage = completeLibrary
                            ? ResourceProvider.GetString("LOCScreenshotUtilitiesDialogResetScreenshotsAll")
                            : ResourceProvider.GetString("LOCScreenshotUtilitiesDialogResetScreenshots");

                        if (API.Instance.Dialogs.ShowMessage(warningMessage, string.Empty, MessageBoxButton.YesNo, MessageBoxImage.Question)
                            == MessageBoxResult.No)
                        {
                            return;
                        }

                        break;

                    case ActionModifierType.Ignore:
                        progressMessage = ResourceProvider.GetString("LOCScreenshotUtilitiesProgressDisable");
                        resultMessage = "LOCScreenshotUtilitiesResultDisable";
                        break;

                    case ActionModifierType.Initialize:
                        progressMessage = ResourceProvider.GetString("LOCScreenshotUtilitiesProgressInitialize");
                        break;
                }

                using (API.Instance.Database.BufferedUpdate())
                {
                    var globalProgressOptions = new GlobalProgressOptions(
                        $"{ResourceProvider.GetString("LOCScreenshotUtilitiesName")} - {progressMessage}",
                        true
                    )
                    {
                        IsIndeterminate = false
                    };

                    API.Instance.Dialogs.ActivateGlobalProgress(activateGlobalProgress =>
                    {
                        var cancellationToken = activateGlobalProgress.CancelToken;

                        try
                        {
                            activateGlobalProgress.ProgressMaxValue = games.Count;

                            foreach (var game in games)
                            {
                                activateGlobalProgress.Text =
                                    $"{ResourceProvider.GetString("LOCScreenshotUtilitiesName")}{Environment.NewLine}{progressMessage}{Environment.NewLine}{game.Name}";

                                if (cancellationToken.IsCancellationRequested)
                                {
                                    break;
                                }

                                switch (actionModifier)
                                {
                                    case ActionModifierType.RefreshScreenshots:
                                        if (AsyncHelper.RunSync(async () => await GetScreenshotsAsync(game, plugin, !onNewGames, providerId, cancellationToken)))
                                        {
                                            gamesAffected++;
                                        }

                                        break;

                                    case ActionModifierType.RefreshThumbnails:
                                        if (AsyncHelper.RunSync(async () =>
                                            await RefreshThumbnailsAsync(game, plugin, providerId, cancellationToken)))
                                        {
                                            gamesAffected++;
                                        }

                                        break;

                                    case ActionModifierType.Reset:
                                        if (ResetScreenshots(game, providerId))
                                        {
                                            gamesAffected++;
                                        }

                                        break;

                                    case ActionModifierType.Ignore:
                                        SetGameToIgnore(game, plugin, providerId, cancellationToken);
                                        gamesAffected++;
                                        break;

                                    case ActionModifierType.Initialize:
                                        AsyncHelper.RunSync(async () => await PrepareScreenshotsAsync(game, plugin, true, false, cancellationToken));
                                        break;
                                }

                                activateGlobalProgress.CurrentProgressValue++;
                            }
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            // Cancelled in the progress dialog: not an error.
                        }
                        catch (Exception ex)
                        {
                            Log.Error(ex);
                        }

                        // Rebuilt thumbnails keep their paths, so drop the old bitmaps before any of these games is shown again.
                        // Own try: it also runs after a cancel, since the games refreshed until then were rebuilt.
                        try
                        {
                            if (actionModifier == ActionModifierType.RefreshThumbnails && gamesAffected > 0)
                            {
                                API.Instance.MainView.UIDispatcher.Invoke(() => LocalFileImageConverter.ClearCachedImages());
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.Error(ex);
                        }

                        // Bulk work never touches the display: the open game gets one reload job instead.
                        var openGame = games.FirstOrDefault(g => g.Id == plugin.JobRunner.OpenGameId);

                        if (openGame != null)
                        {
                            plugin.JobRunner.EnqueueIfOpen(openGame.Id, token => PrepareScreenshotsAsync(openGame, plugin, false, true, token));
                        }
                    }, globalProgressOptions);
                }

                Cursor.Current = Cursors.Default;

                if (!onNewGames)
                {
                    API.Instance.Dialogs.ShowMessage(string.Format(ResourceProvider.GetString(resultMessage), gamesAffected));
                }
            }
            finally
            {
                Cursor.Current = Cursors.Default;
            }
        }

        internal static async Task<bool> GetScreenshotsAsync(Game game, ScreenshotUtilities plugin, bool forceUpdate, Guid providerId, CancellationToken cancellationToken)
        {
            var needsRefresh = false;

            if (!plugin.ProvidersInitialized)
            {
                InitializeProviders(plugin);
            }

            var screenshotGroups = new ScreenshotGroups(plugin.GetPluginUserDataPath(), game.Id);

            var firstProviderWithScreenshots = Guid.Empty;

            foreach (var provider in plugin.ScreenshotProviders
                .Where(p => p.SupportsAutomaticScreenshots && (providerId == default || p.Id == providerId))
                .OrderBy(p => plugin.Settings.Settings.ProviderSettings[p.ProviderName].Priority)
                .ThenBy(p => p.ProviderName))
            {
                // Skip providers that are set to only fetch manually if this is not a forced update
                if (plugin.Settings.Settings.ProviderSettings[provider.ProviderName].FetchMode == ScreenshotFetchMode.OnlyManually && !forceUpdate)
                {
                    continue;
                }

                var existingGroup = screenshotGroups.FirstOrDefault(g => g.Provider?.Id == provider.Id);

                if (existingGroup?.Provider?.Id == provider.Id)
                {
                    // Remember the first provider with screenshots to allow skipping providers that
                    // are set to only fetch if first if they don't have any screenshots and aren't
                    // the first provider with screenshots
                    if (existingGroup.Screenshots.Count > 0 && firstProviderWithScreenshots == Guid.Empty)
                    {
                        firstProviderWithScreenshots = provider.Id;
                    }

                    // Skip providers that are set to ignore the game or the last update is within
                    // the refresh interval if it's not a forced update
                    if (existingGroup.IgnoreGame || (!forceUpdate
                        && existingGroup.LastUpdate != null
                        && (existingGroup.LastUpdate > DateTime.Now.AddDays(plugin.Settings.Settings.ProviderSettings[provider.ProviderName].DaysUntilRefresh * -1))))
                    {
                        continue;
                    }
                }

                // Skip providers that are set to only fetch if first if they don't have any
                // screenshots and aren't the first provider with screenshots
                if ((existingGroup?.Screenshots.Count ?? 0) == 0
                    && firstProviderWithScreenshots != provider.Id
                    && firstProviderWithScreenshots != Guid.Empty
                    && plugin.Settings.Settings.ProviderSettings[provider.ProviderName].FetchMode == ScreenshotFetchMode.OnlyIfFirst)
                {
                    continue;
                }

                needsRefresh |= await provider.CleanUpAsync(game, cancellationToken);
                needsRefresh |= await provider.GetScreenshotsAsync(game, plugin.Settings.Settings.ProviderSettings[provider.ProviderName].DaysUntilRefresh, forceUpdate, cancellationToken);
            }

            return needsRefresh;
        }

        internal static void HandleGameStopped(ScreenshotUtilities plugin, Game game)
            => RunForGame(game, plugin, async token =>
            {
                foreach (var provider in plugin.ScreenshotProviders)
                {
                    await provider.HandleGameStoppedAsync(game, token);
                }
            });

        internal static void InitializeProviders(ScreenshotUtilities plugin)
        {
            if (plugin.ProvidersInitialized)
            {
                return;
            }

            plugin.ScreenshotProviders.Clear();

            plugin.Settings.Settings.ProviderSettings = plugin.Settings.Settings.ProviderSettings ?? new Dictionary<string, ProviderSettings>();

            var skippedAny = false;

            foreach (var provider in API.Instance.Addons.Plugins)
            {
                var type = provider.GetType();

                if ((type == null) || (type.GetInterface("IScreenshotProviderPlugin") == null))
                {
                    continue;
                }

                ScreenshotProviderPlugin screenshotProvider;

                try
                {
                    screenshotProvider = new ScreenshotProviderPlugin(provider);

                    if (string.IsNullOrEmpty(screenshotProvider.ProviderName))
                    {
                        throw new InvalidOperationException("ProviderName is null or empty.");
                    }
                }
                catch (Exception ex)
                {
                    // One provider with broken metadata must not break the others.
                    Log.Error(ex, $"Skipping screenshot provider {type.Name}");
                    skippedAny = true;
                    continue;
                }

                plugin.ScreenshotProviders.Add(screenshotProvider);

                if (!plugin.Settings.Settings.ProviderSettings.ContainsKey(screenshotProvider.ProviderName))
                {
                    plugin.Settings.Settings.ProviderSettings[screenshotProvider.ProviderName] = new ProviderSettings();
                }
            }

            // A temporarily broken provider keeps its saved settings.
            if (!skippedAny)
            {
                plugin.Settings.Settings.ProviderSettings.RemoveAll(x => plugin.ScreenshotProviders.All(p => p.ProviderName != x.Key));
            }

            plugin.ProvidersInitialized = true;
        }

        internal static void OpenScreenshotViewer(Game game, ScreenshotUtilities plugin)
        {
            var window = ScreenshotViewerViewModel.GetWindow(plugin, game);

            if (window == null)
            {
                return;
            }

            window.ShowDialog();
        }

        /// <summary>
        /// Takes each group's sort order from its provider's settings (kept if it has none), then
        /// sorts by sort order, then name.
        /// </summary>
        internal static void SortGroups(ScreenshotGroups groups, IDictionary<string, ProviderSettings> providerSettings)
        {
            foreach (var group in groups)
            {
                if (group.Provider?.Name != null && providerSettings != null
                    && providerSettings.TryGetValue(group.Provider.Name, out var settings) && settings != null)
                {
                    group.SortOrder = settings.SortOrder;
                }
            }

            groups.Sort(g => g.Name);
            groups.Sort(g => g.SortOrder);
        }

        /// <summary>
        /// The providers of the groups, one per Id, for the game menu, by their settings' sort order (last
        /// when they have none), then name.
        /// </summary>
        internal static List<ScreenshotProvider> MenuProviders(IEnumerable<ScreenshotGroup> groups, IDictionary<string, ProviderSettings> providerSettings)
        {
            if (groups == null)
            {
                return new List<ScreenshotProvider>();
            }

            return groups
                .Select(g => g.Provider)
                .Where(p => p != null)
                .GroupBy(p => p.Id) // each group loaded from disk carries its own provider instance
                .Select(same => same.FirstOrDefault(p => SortOrderOf(p.Name, providerSettings) != int.MaxValue) ?? same.First()) // a renamed provider leaves groups with its stale name
                .OrderBy(p => SortOrderOf(p.Name, providerSettings))
                .ThenBy(p => p.Name)
                .ToList();
        }

        private static int SortOrderOf(string providerName, IDictionary<string, ProviderSettings> providerSettings) =>
            providerName != null && providerSettings != null
                && providerSettings.TryGetValue(providerName, out var settings) && settings != null
                ? settings.SortOrder
                : int.MaxValue;

        /// <summary>
        /// True when the result would show exactly what is shown: every field the viewer control or
        /// the Fluent11 strip displays matches, in the same order. A null side or a group without
        /// provider never matches.
        /// </summary>
        internal static bool SameDisplay(ScreenshotGroups shown, ScreenshotGroups result) =>
            shown != null && result != null && shown.Count == result.Count && shown.Zip(result, SameGroup).All(same => same);

        private static bool SameGroup(ScreenshotGroup shown, ScreenshotGroup result) =>
            shown.Provider != null && result.Provider != null
            && shown.Provider.Id == result.Provider.Id
            && string.Equals(shown.Provider.Name, result.Provider.Name, StringComparison.Ordinal)
            && string.Equals(shown.Name, result.Name, StringComparison.Ordinal)
            && shown.ScreenshotCount == result.ScreenshotCount
            && shown.Screenshots.Zip(result.Screenshots, (a, b) =>
                string.Equals(a.Path, b.Path, StringComparison.Ordinal)
                && string.Equals(a.DisplayThumbnail, b.DisplayThumbnail, StringComparison.Ordinal)
                && string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                && a.VideoPath == b.VideoPath).All(same => same);

        /// <param name="refreshControl">False for work that must not touch the display (bulk actions).
        /// Otherwise the groups are shown only if the game is still open (see <see cref="ScreenshotUtilities.ApplyGroups"/>).</param>
        /// <param name="clearImageCache">Passed on to <see cref="ScreenshotUtilities.ApplyGroups"/>.</param>
        /// <param name="showSaved">Selection job only: shows the saved screenshots before the refresh,
        /// and the refreshed result only if it differs from them.</param>
        internal static async Task PrepareScreenshotsAsync(Game game, ScreenshotUtilities plugin, bool getFromSource, bool refreshControl, CancellationToken cancellationToken, bool clearImageCache = false, bool showSaved = false)
        {
            ScreenshotGroups saved = null;

            try
            {
                if (showSaved && refreshControl)
                {
                    var savedGroups = new ScreenshotGroups();
                    savedGroups.CreateGroupsFromFiles(plugin.GetPluginUserDataPath(), game.Id, false);

                    if (savedGroups.ScreenshotCount > 0)
                    {
                        SortGroups(savedGroups, plugin.Settings.Settings.ProviderSettings);
                        plugin.ApplyGroups(game.Id, savedGroups, cancellationToken);
                        saved = savedGroups;
                    }
                }

                if (plugin.Settings.Settings.Debug)
                {
                    API.Instance.MainView.UIDispatcher.Invoke(() => Log.Debug($"PrepareScreenshots {game.Name}: Getting screenshots"));
                }

                if (getFromSource)
                {
                    await GetScreenshotsAsync(game, plugin, false, default, cancellationToken);
                }

                var groups = new ScreenshotGroups();
                groups.CreateGroupsFromFiles(plugin.GetPluginUserDataPath(), game.Id, false);

                if (plugin.Settings.Settings.Debug)
                {
                    API.Instance.MainView.UIDispatcher.Invoke(() => Log.Debug($"PrepareScreenshots {game.Name}: Create groups: {groups?.Count}"));
                }

                if (groups.Count == 0)
                {
                    // Still applied, so a Reset or Ignore of the open game empties the display.
                    if (refreshControl && !SameDisplay(saved, groups))
                    {
                        plugin.ApplyGroups(game.Id, groups, cancellationToken, clearImageCache);
                    }

                    return;
                }

                // Web groups: cache thumbnails, clear legacy downloads, one save per changed group.
                await groups.CacheThumbnailsAsync(plugin.Settings.Settings.ThumbnailHeight, FileDownloader.Instance(), cancellationToken);

                var localProviderIds = plugin.ScreenshotProviders.Where(p => p.IsLocalProvider).Select(p => p.Id).ToHashSet();

                foreach (var group in groups.Where(g => g.Provider != null && localProviderIds.Contains(g.Provider.Id)))
                {
                    try
                    {
                        if (await group.RefreshThumbnailsAsync(plugin.Settings.Settings.ThumbnailHeight, false, cancellationToken))
                        {
                            group.Save(cancellationToken);
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // One failing group must not stop the others.
                        Log.Error(ex, $"Error building thumbnails for {group.FileName}");
                    }
                }

                // Don't clean up files after a cancelled thumbnail run.
                cancellationToken.ThrowIfCancellationRequested();

                groups.DeleteOrphanedFiles();

                SortGroups(groups, plugin.Settings.Settings.ProviderSettings);

                var updateGame = false;
                updateGame = SetTags(game, plugin, groups);

                if (plugin.Settings.Settings.Debug)
                {
                    Log.Debug($"PrepareScreenshots {game.Name}: Setting current groups: {groups?.Count}");
                }

                // The tag update is DB work for this game, so it isn't bound to the display guard.
                if (updateGame)
                {
                    API.Instance.MainView.UIDispatcher.Invoke(() => API.Instance.Database.Games.Update(game));
                }

                // Unchanged since the saved apply: skip it, so the viewer keeps its selection.
                if (refreshControl && !SameDisplay(saved, groups))
                {
                    plugin.ApplyGroups(game.Id, groups, cancellationToken, clearImageCache);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Error preparing screenshots for {game.Name}");

                if (refreshControl)
                {
                    // A failure here must not escape the catch, which swallowed errors before.
                    try
                    {
                        plugin.ApplyLoadFailure(game.Id, cancellationToken);
                    }
                    catch (Exception applyEx)
                    {
                        Log.Error(applyEx, $"Error collapsing the screenshot viewer for {game.Name}");
                    }
                }
            }
        }

        internal static async Task<bool> RefreshThumbnailsAsync(Game game, ScreenshotUtilities plugin, Guid providerId, CancellationToken cancellationToken)
        {
            try
            {
                var groups = new ScreenshotGroups(plugin.GetPluginUserDataPath(), game.Id);

                return await groups.RefreshAllThumbnailsAsync(plugin.Settings.Settings.ThumbnailHeight,
                    providerId,
                    FileDownloader.Instance(),
                    cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Logged per game, so a bulk refresh continues with the next one.
                Log.Error(ex, $"Error refreshing thumbnails for {game.Name}");
                return false;
            }
        }

        internal static bool ResetScreenshots(Game game, Guid providerId = default) => ScreenshotHelper.RemoveScreenshots(game, true, providerId);

        /// <summary>
        /// Runs the action for the game, then reloads its screenshots. For the open game this is a
        /// queued job that ends with the display update. Other games run at once without display.
        /// </summary>
        internal static void RunForGame(Game game, ScreenshotUtilities plugin, Func<CancellationToken, Task> action, bool clearImageCache = false)
        {
            if (!plugin.JobRunner.EnqueueIfOpen(game.Id, async token =>
                {
                    await action(token);
                    await PrepareScreenshotsAsync(game, plugin, true, true, token, clearImageCache);
                }))
            {
                _ = RunDirectAsync(game, plugin, action, clearImageCache);
            }
        }

        internal static void SearchScreenshots(Game game, ScreenshotUtilities plugin, Guid providerId = default)
        {
            if (!plugin.ProvidersInitialized)
            {
                InitializeProviders(plugin);
            }

            // The dialogs run here on the UI thread; the job only gets the chosen identifiers.
            var searches = plugin.ScreenshotProviders
                .Where(p => p.SupportsScreenshotSearch && (providerId == default || p.Id == providerId))
                .Select(p => (Provider: p, Identifier: p.Search(game)))
                .Where(s => !string.IsNullOrEmpty(s.Identifier))
                .ToList();

            if (searches.Count == 0)
            {
                return;
            }

            RunForGame(game, plugin, async token =>
            {
                foreach (var (provider, identifier) in searches)
                {
                    await provider.GetScreenshotsManualAsync(game, identifier, token);
                }
            });
        }

        internal static void SetGameToIgnore(Game game, ScreenshotUtilities plugin, Guid providerId, CancellationToken cancellationToken)
        {
            var groups = new ScreenshotGroups(plugin.GetPluginUserDataPath(), game.Id);

            if (groups == null || groups.Count == 0)
            {
                return;
            }

            foreach (var group in groups.GroupsOfProvider(providerId))
            {
                group.IgnoreGame = true;
                group.Screenshots.Clear();
                group.Save(cancellationToken);
            }
        }

        /// <summary>
        /// Fetches <paramref name="url"/>, writes it to <c>{tempFolder}\{Guid}{ext}</c>, passes that
        /// file to <paramref name="action"/> and deletes it again. Bytes the viewer can't decode count
        /// as a failed fetch. A failure is logged and nothing else happens; the temp file is always
        /// deleted.
        /// </summary>
        internal static async Task WithTempFileAsync(string url, FileDownloader downloader, string tempFolder, Action<string> action, CancellationToken cancellationToken)
        {
            string path = null;

            try
            {
                var bytes = await downloader.DownloadFileAsync(new Uri(url), cancellationToken);
                // An error page served with 200 must never replace the game's media.
                MediaHelper.EnsureDecodable(bytes);
                Directory.CreateDirectory(tempFolder);
                path = Path.Combine(tempFolder, $"{Guid.NewGuid()}{FileHelper.GetFileExtensionFromUrl(url)}");
                File.WriteAllBytes(path, bytes);
                action(path);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Error using screenshot {url}");
            }
            finally
            {
                if (path != null)
                {
                    FullResImageCache.DeleteFile(path);
                }
            }
        }

        private static async Task RunDirectAsync(Game game, ScreenshotUtilities plugin, Func<CancellationToken, Task> action, bool clearImageCache)
        {
            try
            {
                await action(CancellationToken.None);
                await PrepareScreenshotsAsync(game, plugin, true, false, CancellationToken.None);

                // No display update here, so the rebuilt thumbnails' old bitmaps are dropped directly.
                if (clearImageCache)
                {
                    API.Instance.MainView.UIDispatcher.Invoke(() => LocalFileImageConverter.ClearCachedImages());
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Error processing screenshots for {game.Name}");
            }
        }

        private static bool SetTags(Game game, ScreenshotUtilities plugin, ScreenshotGroups groups)
        {
            var updateGame = false;

            foreach (var provider in plugin.ScreenshotProviders)
            {
                var tagToSet = plugin.Settings.Settings.ProviderSettings[provider.ProviderName].TagWhenHavingScreenshots;

                if (string.IsNullOrEmpty(tagToSet))
                {
                    continue;
                }

                var tagId = new TypeTag().AddDbObject(tagToSet);

                var group = groups.FirstOrDefault(g => g.Provider?.Id == provider.Id);

                if (group == null || group.Screenshots.Count == 0)
                {
                    updateGame |= game.TagIds.Remove(tagId);
                }
                else
                {
                    if (!game.TagIds.Contains(tagId))
                    {
                        game.TagIds.Add(tagId);

                        updateGame = true;
                    }
                }
            }

            return updateGame;
        }
    }
}
