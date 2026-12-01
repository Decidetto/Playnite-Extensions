using KNARZhelper;
using KNARZhelper.Controls;
using KNARZhelper.ScreenshotsCommon;
using KNARZhelper.ScreenshotsCommon.Models;
using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using ScreenshotUtilitiesLocalProvider.Models;
using ScreenshotUtilitiesLocalProvider.ViewModels;
using ScreenshotUtilitiesLocalProvider.Views;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace ScreenshotUtilitiesLocalProvider
{
    public class ScreenshotUtilitiesLocalProvider : GenericPlugin, IScreenshotProviderPlugin
    {
        public static StringExpander StringExpander = new StringExpander();

        public ScreenshotUtilitiesLocalProvider(IPlayniteAPI api) : base(api)
        {
            Settings = new SettingsViewModel(this);
            Properties = new GenericPluginProperties
            {
                HasSettings = true
            };

            ResourceHelper.LoadIconFont(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location));
        }

        public override Guid Id { get; } = Guid.Parse("a049eff8-fd41-4dbc-9e35-01acc6b1a0cb");

        public bool IsLocalProvider { get; set; } = true;

        public string ProviderName { get; set; } = "Local";

        public bool SupportsAutomaticScreenshots { get; set; } = true;

        public bool SupportsScreenshotSearch { get; set; } = false;

        private SettingsViewModel Settings { get; set; }

        public async Task<bool> CleanUpAsync(Game game, CancellationToken cancellationToken) => await ScreenshotHelper.DeleteOrphanedJsonFiles(game.Id, Id);

        public async Task<bool> GetScreenshotsAsync(Game game, int daysSinceLastUpdate, bool forceUpdate, CancellationToken cancellationToken) => await FetchScreenshotsAsync(game, daysSinceLastUpdate, forceUpdate, cancellationToken);

        public string GetScreenshotSearchResult(Game game, string searchTerm) => throw new NotImplementedException();

        public async Task<bool> GetScreenshotsManualAsync(Game game, string gameIdentifier, CancellationToken cancellationToken) => throw new NotImplementedException();

        public override ISettings GetSettings(bool firstRunSettings) => Settings;

        public override UserControl GetSettingsView(bool firstRunSettings) => new SettingsView();

        public async Task<bool> HandleGameStoppedAsync(Game game, CancellationToken cancellationToken) => await FetchScreenshotsAsync(game, 0, true, cancellationToken);

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            if (!ScreenshotHelper.IsScreenshotUtilitiesInstalled)
            {
                var notificationMessage = new NotificationMessage("Screenshot Utilities Local Provider", "Screenshot Utilities has to be installed for this addon to work!", NotificationType.Error);

                PlayniteApi.Notifications.Add(notificationMessage);

                return;
            }

            Settings.Settings.GameProfiles.ForEach(p => p.SetGame(p.GameId));
        }

        private async Task<bool> FetchScreenshotsAsync(Game game, int daysSinceLastUpdate, bool forceUpdate, CancellationToken cancellationToken)
        {
            try
            {
                // return when the main addon isn't installed.
                if (!ScreenshotHelper.IsScreenshotUtilitiesInstalled || game == null)
                {
                    return false;
                }

                var (fileExists, screenshotGroup) = ScreenshotHelper.LoadGroup(game, ProviderName, Id);

                // return if we don't want to force an update and the last update was inside the
                // days configured.
                if (!forceUpdate
                    && screenshotGroup.LastUpdate != null
                    && (screenshotGroup.LastUpdate > DateTime.Now.AddDays(daysSinceLastUpdate * -1)))
                {
                    return false;
                }

                if (!fileExists)
                {
                    screenshotGroup.GameIdentifier = game.Id.ToString();
                }

                var screenshots = new List<Screenshot>();

                var folderConfigs = new List<FolderConfig>();

                var gameProfile = Settings.Settings.GameProfiles.FirstOrDefault(p => p.GameId.Equals(game.Id));

                if (gameProfile != null)
                {
                    folderConfigs.AddRange(gameProfile.FolderConfigs?.Where(c => c.Active));
                }

                if (!gameProfile?.OverrideGlobalConfigs ?? true)
                {
                    var globalProfile = Settings.Settings.GameProfiles.FirstOrDefault(p => p.GameId.Equals(default));

                    folderConfigs.AddRange(globalProfile.FolderConfigs?.Where(c => c.Active));
                }

                foreach (var folderConfig in folderConfigs)
                {
                    // TODO: Try to distinct images by path here.
                    screenshots.AddRange(folderConfig.LoadScreenshots(game));
                }

                var screenshotsToRemove = screenshotGroup.Screenshots.Where(s => !screenshots.Any(f => f.Path == s.Path)).ToList();
                var screenshotsToAdd = screenshots.Where(s => !screenshotGroup.Screenshots.Any(f => f.Path == s.Path)).GroupBy(s => s.Path).Select(s => s.First()).ToList();

                screenshotGroup.Screenshots.RemoveRange(screenshotsToRemove);
                screenshotGroup.Screenshots.AddRange(screenshotsToAdd);

                var sortOrder = 0;

                foreach (var screenshot in screenshotGroup.Screenshots.OrderBy(s => s.Name))
                {
                    sortOrder++;
                    screenshot.SortOrder = sortOrder;
                }

                cancellationToken.ThrowIfCancellationRequested();

                ScreenshotHelper.SaveScreenshotGroupJson(game, screenshotGroup);

                return screenshotsToRemove.Count > 0 || screenshotsToAdd.Count > 0;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Error fetching screenshots for {game.Name}");
                return false;
            }
        }
    }
}
