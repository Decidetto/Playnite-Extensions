using KNARZhelper;
using KNARZhelper.MetadataCommon.DatabaseObjectTypes;
using KNARZhelper.ScreenshotsCommon;
using KNARZhelper.ScreenshotsCommon.Models;
using Playnite.SDK;
using Playnite.SDK.Models;
using ScreenshotUtilities.Models;
using ScreenshotUtilities.ViewModels;
using System;
using System.Collections.Generic;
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
        Download,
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
                    case ActionModifierType.Download:
                        RunForGame(game, plugin, token => DownloadScreenshotsAsync(game, plugin, providerId, token));
                        break;

                    case ActionModifierType.RefreshScreenshots:
                        RunForGame(game, plugin, token => GetScreenshotsAsync(game, plugin, true, providerId, token));
                        break;

                    case ActionModifierType.RefreshThumbnails:
                        RunForGame(game, plugin, token => RefreshThumbnailsAsync(game, plugin, providerId, token));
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
                    case ActionModifierType.Download:
                        progressMessage = ResourceProvider.GetString("LOCScreenshotUtilitiesProgressDownload");
                        resultMessage = "LOCScreenshotUtilitiesResultDownload";
                        break;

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
                                    case ActionModifierType.Download:
                                        if (AsyncHelper.RunSync(async () => await DownloadScreenshotsAsync(game, plugin, providerId, cancellationToken)))
                                        {
                                            gamesAffected++;
                                        }

                                        break;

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

        internal static async Task<bool> DownloadScreenshotsAsync(Game game, ScreenshotUtilities plugin, Guid providerGuid, CancellationToken cancellationToken)
        {
            var groups = new ScreenshotGroups(plugin.GetPluginUserDataPath(), game.Id);

            return await groups.DownloadAllAsync(plugin.Settings.Settings.ThumbnailHeight, new HashSet<Guid> { providerGuid }, cancellationToken);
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

        /// <param name="refreshControl">False for work that must not touch the display (bulk actions).
        /// Otherwise the groups are shown only if the game is still open (see <see cref="ScreenshotUtilities.ApplyGroups"/>).</param>
        internal static async Task PrepareScreenshotsAsync(Game game, ScreenshotUtilities plugin, bool getFromSource, bool refreshControl, CancellationToken cancellationToken)
        {
            try
            {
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
                    if (refreshControl)
                    {
                        plugin.ApplyGroups(game.Id, groups, cancellationToken);
                    }

                    return;
                }

                var providersToDownload = plugin.ScreenshotProviders
                    .Where(p => plugin.Settings.Settings.ProviderSettings[p.ProviderName].DownloadAutomatically
                        && plugin.ScreenshotProviders.Any(sp => sp.Id == p.Id && !sp.IsLocalProvider))
                    .Select(p => p.Id)
                    .ToHashSet();

                if (providersToDownload.Count > 0)
                {
                    if (plugin.Settings.Settings.Debug)
                    {
                        API.Instance.MainView.UIDispatcher.Invoke(() => Log.Debug($"PrepareScreenshots {game.Name}: Downloading"));
                    }

                    if (((plugin.Settings.Settings.DownloadFilter.Count == 0)
                        || plugin.Settings.Settings.DownloadFilter.Any(f => f.ExistsInGame(game)))
                        && !groups.IsEverythingDownloaded)
                    {
                        await groups.DownloadAllAsync(plugin.Settings.Settings.ThumbnailHeight, providersToDownload, cancellationToken);
                    }
                }

                var providersToCreateThumbnails = plugin.ScreenshotProviders
                    .Where(p => plugin.Settings.Settings.ProviderSettings[p.ProviderName].AlwaysCreateThumbnails && !plugin.Settings.Settings.ProviderSettings[p.ProviderName].DownloadAutomatically)
                    .Select(p => p.Id)
                    .ToHashSet();

                if (providersToCreateThumbnails.Count > 0)
                {
                    if (plugin.Settings.Settings.Debug)
                    {
                        API.Instance.MainView.UIDispatcher.Invoke(() => Log.Debug($"PrepareScreenshots {game.Name}: Creating thumbnails"));
                    }

                    foreach (var group in groups)
                    {
                        if (providersToCreateThumbnails.Contains(group.Provider.Id))
                        {
                            await group.RefreshThumbnailsAsync(plugin.Settings.Settings.ThumbnailHeight, false, true, cancellationToken);
                        }
                    }
                }

                // Don't clean up files after a cancelled download or thumbnail run.
                cancellationToken.ThrowIfCancellationRequested();

                groups.DeleteOrphanedFiles();

                foreach (var group in groups)
                {
                    if (plugin.Settings.Settings.ProviderSettings.ContainsKey(group.Provider.Name))
                    {
                        group.SortOrder = plugin.Settings.Settings.ProviderSettings[group.Provider.Name].SortOrder;
                    }
                }

                groups.Sort(g => g.Name);
                groups.Sort(g => g.SortOrder);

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

                if (refreshControl)
                {
                    plugin.ApplyGroups(game.Id, groups, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Error preparing screenshots for {game.Name}");
            }
        }

        internal static async Task<bool> RefreshThumbnailsAsync(Game game, ScreenshotUtilities plugin, Guid providerId, CancellationToken cancellationToken)
        {
            var groups = new ScreenshotGroups(plugin.GetPluginUserDataPath(), game.Id);

            return await groups.RefreshAllThumbnailsAsync(plugin.Settings.Settings.ThumbnailHeight,
                providerId,
                plugin.Settings.Settings.ProviderSettings[plugin.ScreenshotProviders.First(p => p.Id == providerId).ProviderName].AlwaysCreateThumbnails,
                cancellationToken);
        }

        internal static bool ResetScreenshots(Game game, Guid providerId = default) => ScreenshotHelper.RemoveScreenshots(game, true, providerId);

        /// <summary>
        /// Runs the action for the game, then reloads its screenshots. For the open game this is a
        /// queued job that ends with the display update. Other games run at once without display.
        /// </summary>
        internal static void RunForGame(Game game, ScreenshotUtilities plugin, Func<CancellationToken, Task> action)
        {
            if (!plugin.JobRunner.EnqueueIfOpen(game.Id, async token =>
                {
                    await action(token);
                    await PrepareScreenshotsAsync(game, plugin, true, true, token);
                }))
            {
                _ = RunDirectAsync(game, plugin, action);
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

            foreach (var group in groups.Where(g => providerId == default || g.Provider.Id == providerId))
            {
                group.IgnoreGame = true;
                group.Screenshots.Clear();
                group.Save(cancellationToken);
            }
        }

        private static async Task RunDirectAsync(Game game, ScreenshotUtilities plugin, Func<CancellationToken, Task> action)
        {
            try
            {
                await action(CancellationToken.None);
                await PrepareScreenshotsAsync(game, plugin, true, false, CancellationToken.None);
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

                var group = groups.FirstOrDefault(g => g.Provider.Id == provider.Id);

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
