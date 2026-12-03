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
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenshotUtilitiesSteamProvider
{
    public class ScreenshotUtilitiesSteamProvider : GenericPlugin, IScreenshotProviderPlugin
    {
        private readonly string _searchUrl = "https://steamcommunity.com/actions/SearchApps/";

        public ScreenshotUtilitiesSteamProvider(IPlayniteAPI api) : base(api)
        {
            Properties = new GenericPluginProperties
            {
                HasSettings = false
            };
        }

        public override Guid Id { get; } = Guid.Parse("074c1cc0-a3ec-4ea2-a136-b6a01fbf0fae");
        public bool IsLocalProvider { get; set; } = false;
        public string ProviderName { get; set; } = "Steam";
        public bool SupportsAutomaticScreenshots { get; set; } = true;
        public bool SupportsScreenshotSearch { get; set; } = true;

        public async Task<bool> CleanUpAsync(Game game, CancellationToken cancellationToken) => await ScreenshotHelper.DeleteOrphanedJsonFiles(game.Id, Id);

        public async Task<bool> GetScreenshotsAsync(Game game, int daysSinceLastUpdate, bool forceUpdate, CancellationToken cancellationToken) => await FetchScreenshotsAsync(game, daysSinceLastUpdate, forceUpdate, null, cancellationToken);

        public string GetScreenshotSearchResult(Game game, string searchTerm)
        {
            var games = ApiHelper.GetJsonFromApi<List<SteamSearchResult>>($"{_searchUrl}{searchTerm.UrlEncode()}", ProviderName, Encoding.UTF8);

            if (!(games?.Any() ?? false))
            {
                return null;
            }

            var result = new List<ScreenshotSearchResult>(games.Select(g => new ScreenshotSearchResult
            {
                Name = g.Name,
                Description = g.Appid,
                Identifier = g.Appid
            }));

            return Serialization.ToJson(result);
        }

        public async Task<bool> GetScreenshotsManualAsync(Game game, string gameIdentifier, CancellationToken cancellationToken) => await FetchScreenshotsAsync(game, 0, true, gameIdentifier, cancellationToken);

        public async Task<bool> HandleGameStoppedAsync(Game game, CancellationToken cancellationToken) => false;

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            if (!ScreenshotHelper.IsScreenshotUtilitiesInstalled)
            {
                var notificationMessage = new NotificationMessage("Screenshot Utilities Steam Provider", "Screenshot Utilities has to be installed for this addon to work!", NotificationType.Error);

                PlayniteApi.Notifications.Add(notificationMessage);
            }
        }

        private async Task<bool> FetchScreenshotsAsync(Game game, int daysSinceLastUpdate, bool forceUpdate, string steamId, CancellationToken cancellationToken)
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
                if (steamId != default && steamId.Equals(screenshotGroup.GameIdentifier))
                {
                    return false;
                }

                // Get the right name to search for.
                var searchName = GetSteamId(game, screenshotGroup, steamId);

                if (string.IsNullOrEmpty(searchName))
                {
                    return false;
                }

                // We need to reset the file if we got a new steamId from the method call and it's
                // not the same we already got.
                if (!fileExists || (steamId != default && !searchName.Equals(screenshotGroup.GameIdentifier)))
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

        private string GetSteamId(Game game, ScreenshotGroup screenshotGroup, string steamId = default)
        {
            var searchSteamId = steamId;

            if (searchSteamId == default)
            {
                searchSteamId = screenshotGroup.GameIdentifier;
            }

            if (searchSteamId == default)
            {
                searchSteamId = SteamHelper.GetSteamId(game);
            }

            return searchSteamId;
        }

        private async Task<bool> LoadScreenshotsFromSourceAsync(ScreenshotGroup screenshotGroup, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(screenshotGroup.GameIdentifier))
            {
                return false;
            }

            var apiUrl = $"https://store.steampowered.com/api/appdetails?appids={screenshotGroup.GameIdentifier}";

            var result = await ApiHelper.GetJsonFromApiAsync<SteamAppDetails>(apiUrl, ProviderName, cancellationToken: cancellationToken);

            var updated = false;

            if (!(result is null) && !(result[screenshotGroup.GameIdentifier].Data.Screenshots is null) && (result[screenshotGroup.GameIdentifier].Data.Screenshots?.Count) != 0)
            {
                screenshotGroup.Screenshots
                    .AddRange(result[screenshotGroup.GameIdentifier].Data.Screenshots
                    .Where(s => !screenshotGroup.Screenshots.Any(es => es.Path.StripUriParams().Equals(s.PathFull.StripUriParams())))
                    .Select(s =>
                   new KNARZhelper.ScreenshotsCommon.Models.Screenshot(s.PathFull.StripUriParams())
                   {
                       ThumbnailPath = s.PathThumbnail.StripUriParams(),
                       SortOrder = s.Id,
                       Type = MediaType.Promoshot
                   }));

                screenshotGroup.Screenshots
                .AddRange(result[screenshotGroup.GameIdentifier].Data.Movies
                .Where(m => m.Mp4?.Max != null && !screenshotGroup.Screenshots.Any(es => es.Path.StripUriParams().Equals(m.Mp4.Max.StripUriParams())))
                .Select(m =>
               new KNARZhelper.ScreenshotsCommon.Models.Screenshot(m.Mp4.Max.StripUriParams(), m.Name)
               {
                   ThumbnailPath = m.Thumbnail.StripUriParams(),
                   SortOrder = m.Id,
                   Type = MediaType.PromoVideo
               }));

                updated = true;
            }

            return updated;
        }
    }
}
