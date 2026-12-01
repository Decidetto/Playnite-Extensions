using KNARZhelper;
using KNARZhelper.ScreenshotsCommon;
using KNARZhelper.ScreenshotsCommon.Models;
using Playnite.SDK;
using Playnite.SDK.Data;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace ScreenshotUtilitiesGOGProvider
{
    public class ScreenshotUtilitiesGOGProvider : GenericPlugin, IScreenshotProviderPlugin
    {
        public static Guid GogId = Guid.Parse("aebe8b7c-6dc3-4a66-af31-e7375c6b5e9e");
        public static Guid GogOssId = Guid.Parse("03689811-3F33-4DFB-A121-2EE168FB9A5C");

        private readonly string _searchUrl = "https://catalog.gog.com/v1/catalog?limit=100&locale=en&order=desc:score&page=1&productType=in:game,pack&query=like:";

        public ScreenshotUtilitiesGOGProvider(IPlayniteAPI api) : base(api)
        {
            Settings = new ScreenshotUtilitiesGOGProviderSettingsViewModel(this);
            Properties = new GenericPluginProperties
            {
                HasSettings = false
            };
        }

        public override Guid Id { get; } = Guid.Parse("228c70e8-7c89-46fc-b2c8-6e97966d01a4");
        public bool IsLocalProvider { get; set; } = false;
        public string ProviderName { get; set; } = "GOG";
        public bool SupportsAutomaticScreenshots { get; set; } = true;
        public bool SupportsScreenshotSearch { get; set; } = true;
        private ScreenshotUtilitiesGOGProviderSettingsViewModel Settings { get; set; }

        public async Task<bool> CleanUpAsync(Game game, CancellationToken cancellationToken) => await ScreenshotHelper.DeleteOrphanedJsonFiles(game.Id, Id);

        public async Task<bool> GetScreenshotsAsync(Game game, int daysSinceLastUpdate, bool forceUpdate, CancellationToken cancellationToken) => await FetchScreenshotsAsync(game, daysSinceLastUpdate, forceUpdate, null, cancellationToken);

        public string GetScreenshotSearchResult(Game game, string searchTerm)
        {
            var gogSearchResult = ApiHelper.GetJsonFromApi<GogSearchResult>($"{_searchUrl}{searchTerm.RemoveDiacritics().UrlEncode()}", ProviderName);

            var searchResults = new List<GenericItemOption>();

            if (!gogSearchResult?.Products?.Any() ?? true)
            {
                return null;
            }

            var result = new List<ScreenshotSearchResult>(gogSearchResult.Products.Select(product => new ScreenshotSearchResult
            {
                Name = product.Title,
                Description = $"{product.ReleaseDate} -  ID {product.Id}",
                Identifier = product.Id
            }));

            return Serialization.ToJson(result);
        }

        public async Task<bool> GetScreenshotsManualAsync(Game game, string gameIdentifier, CancellationToken cancellationToken) => await FetchScreenshotsAsync(game, 0, true, gameIdentifier, cancellationToken);

        public override ISettings GetSettings(bool firstRunSettings) => Settings;

        public override UserControl GetSettingsView(bool firstRunSettings) => null;

        public async Task<bool> HandleGameStoppedAsync(Game game, CancellationToken cancellationToken) => false;

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            if (!ScreenshotHelper.IsScreenshotUtilitiesInstalled)
            {
                var notificationMessage = new NotificationMessage("Screenshot Utilities GOG Provider", "Screenshot Utilities has to be installed for this addon to work!", NotificationType.Error);

                PlayniteApi.Notifications.Add(notificationMessage);
            }
        }

        //new ScreenshotUtilitiesGOGProviderSettingsView();

        private async Task<bool> FetchScreenshotsAsync(Game game, int daysSinceLastUpdate, bool forceUpdate, string gogId, CancellationToken cancellationToken)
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

                // Return if a game was searched and it's the one we already have.
                if (gogId != default && gogId.Equals(screenshotGroup.GameIdentifier))
                {
                    return false;
                }

                // Get the right name to search for.
                var searchName = GetGogId(game, screenshotGroup, gogId);

                if (string.IsNullOrEmpty(searchName))
                {
                    return false;
                }

                // We need to reset the file if we got a new gogId from the method call and it's not
                // the same we already got.
                if (!fileExists || (gogId != default && !searchName.Equals(screenshotGroup.GameIdentifier)))
                {
                    screenshotGroup.GameIdentifier = searchName;

                    screenshotGroup.Screenshots.Clear();
                }

                var updated = await LoadScreenshotsFromSourceAsync(screenshotGroup, cancellationToken);

                ScreenshotHelper.SaveScreenshotGroupJson(game, screenshotGroup);

                return updated;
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

        private string GetGogId(Game game, ScreenshotGroup screenshotGroup, string gogId = default)
        {
            var searchGogId = gogId;

            if (searchGogId == default)
            {
                searchGogId = screenshotGroup.GameIdentifier;
            }

            if ((searchGogId == default) && game.PluginId.IsOneOf(GogId, GogOssId))
            {
                searchGogId = game.GameId;
            }

            return searchGogId;
        }

        private async Task<bool> LoadScreenshotsFromSourceAsync(ScreenshotGroup screenshotGroup, CancellationToken cancellationToken)
        {
            var apiUrl = $"https://api.gog.com/products/{screenshotGroup.GameIdentifier}?expand=screenshots";

            var result = await ApiHelper.GetJsonFromApiAsync<GogApiResult>(apiUrl, ProviderName, cancellationToken: cancellationToken);

            var updated = false;

            if (!(result is null) && !(result.Screenshots is null) && (result.Screenshots?.Count) != 0)
            {
                foreach (var screenshot in result.Screenshots.Where(s => !screenshotGroup.Screenshots.Any(es => es.Path.Contains(s.ImageId))))
                {
                    var imageUrl = screenshot.FormattedImages.Where(fi => fi.FormatterName.Equals("ggvgl")).FirstOrDefault()?.ImageUrl ?? null;
                    var thumbUrl = screenshot.FormattedImages.Where(fi => fi.FormatterName.Equals("ggvgm")).FirstOrDefault()?.ImageUrl ?? null;

                    screenshotGroup.Screenshots.Add(new KNARZhelper.ScreenshotsCommon.Models.Screenshot(imageUrl)
                    {
                        ThumbnailPath = thumbUrl,
                        SortOrder = result.Screenshots.IndexOf(screenshot),
                        Type = MediaType.Promoshot
                    });
                }

                updated = true;
            }

            return updated;
        }
    }
}
