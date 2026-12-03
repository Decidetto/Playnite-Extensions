using KNARZhelper.ScreenshotsCommon;
using KNARZhelper.ScreenshotsCommon.Models;
using Playnite.SDK;
using Playnite.SDK.Data;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace ScreenshotUtilities.Models
{
    public class ScreenshotProviderPlugin : IScreenshotProviderPlugin
    {
        private readonly bool _cleanUpTakesToken;
        private readonly bool _getScreenshotsManualTakesToken;
        private readonly bool _getScreenshotsTakesToken;
        private readonly bool _handleGameStoppedTakesToken;
        private readonly MethodInfo _methodInfoCleanUpAsync = null;
        private readonly MethodInfo _methodInfoGetProviderSettingsView = null;
        private readonly MethodInfo _methodInfoGetScreenshotsAsync = null;
        private readonly MethodInfo _methodInfoGetScreenshotSearchResults = null;
        private readonly MethodInfo _methodInfoGetScreenshotsManualAsync = null;
        private readonly MethodInfo _methodInfoHandleGameStoppedAsync = null;
        private readonly Plugin _plugin;
        private Game _game = null;

        public ScreenshotProviderPlugin(Plugin plugin)
        {
            _plugin = plugin;

            var type = _plugin.GetType();

            var propertyInfoName = type.GetProperty("ProviderName");

            ProviderName = propertyInfoName != null ? Unwrap(() => (string)propertyInfoName.GetValue(_plugin, null)) : type.Name;

            _methodInfoCleanUpAsync = type.GetMethod("CleanUpAsync");
            _methodInfoGetScreenshotsAsync = type.GetMethod("GetScreenshotsAsync");
            _methodInfoGetScreenshotSearchResults = type.GetMethod("GetScreenshotSearchResult");
            _methodInfoGetScreenshotsManualAsync = type.GetMethod("GetScreenshotsManualAsync");
            _methodInfoHandleGameStoppedAsync = type.GetMethod("HandleGameStoppedAsync");

            // Optional: providers whose settings are shown on the Screenshot Utilities settings page.
            var methodInfoSettingsView = type.GetMethod("GetProviderSettingsView", Type.EmptyTypes);
            _methodInfoGetProviderSettingsView = typeof(UserControl).IsAssignableFrom(methodInfoSettingsView?.ReturnType) ? methodInfoSettingsView : null;

            _cleanUpTakesToken = TakesToken(_methodInfoCleanUpAsync);
            _getScreenshotsTakesToken = TakesToken(_methodInfoGetScreenshotsAsync);
            _getScreenshotsManualTakesToken = TakesToken(_methodInfoGetScreenshotsManualAsync);
            _handleGameStoppedTakesToken = TakesToken(_methodInfoHandleGameStoppedAsync);

            var propertyInfoIsLocalProvider = type.GetProperty("IsLocalProvider");

            if (propertyInfoIsLocalProvider != null)
            {
                IsLocalProvider = Unwrap(() => (bool)propertyInfoIsLocalProvider.GetValue(_plugin, null));
            }

            var propertyInfoAutomaticScreenshots = type.GetProperty("SupportsAutomaticScreenshots");

            if (propertyInfoAutomaticScreenshots != null)
            {
                SupportsAutomaticScreenshots = Unwrap(() => (bool)propertyInfoAutomaticScreenshots.GetValue(_plugin, null));
            }

            var propertyInfoScreenshotSearch = type.GetProperty("SupportsScreenshotSearch");

            if (propertyInfoScreenshotSearch != null)
            {
                SupportsScreenshotSearch = Unwrap(() => (bool)propertyInfoScreenshotSearch.GetValue(_plugin, null));
            }
        }

        public bool HasSettingsView => _methodInfoGetProviderSettingsView != null;
        public Guid Id => _plugin.Id;
        public bool IsLocalProvider { get; set; } = false;
        public string ProviderName { get; set; } = null;
        public bool SupportsAutomaticScreenshots { get; set; } = false;
        public bool SupportsScreenshotSearch { get; set; } = false;

        public async Task<bool> CleanUpAsync(Game game, CancellationToken cancellationToken)
        {
            if (_methodInfoCleanUpAsync == null)
            {
                return false;
            }

            return await Invoke(_methodInfoCleanUpAsync, _cleanUpTakesToken, cancellationToken, game);
        }

        public async Task<bool> GetScreenshotsAsync(Game game, int daysSinceLastUpdate, bool forceUpdate, CancellationToken cancellationToken)
        {
            if (!SupportsAutomaticScreenshots || _methodInfoGetScreenshotsAsync == null)
            {
                return false;
            }

            return await Invoke(_methodInfoGetScreenshotsAsync, _getScreenshotsTakesToken, cancellationToken, game, daysSinceLastUpdate, forceUpdate);
        }

        public string GetScreenshotSearchResult(Game game, string searchTerm)
        {
            if (!SupportsScreenshotSearch || _methodInfoGetScreenshotSearchResults == null)
            {
                return null;
            }

            return Unwrap(() => (string)_methodInfoGetScreenshotSearchResults.Invoke(_plugin, new object[] { game, searchTerm }));
        }

        public async Task<bool> GetScreenshotsManualAsync(Game game, string gameIdentifier, CancellationToken cancellationToken)
        {
            if (!SupportsScreenshotSearch || _methodInfoGetScreenshotsManualAsync == null || string.IsNullOrEmpty(gameIdentifier))
            {
                return false;
            }

            return await Invoke(_methodInfoGetScreenshotsManualAsync, _getScreenshotsManualTakesToken, cancellationToken, game, gameIdentifier);
        }

        /// <returns>The provider's own settings view model, or null.</returns>
        public ISettings GetProviderSettings() => _plugin.GetSettings(false);

        /// <returns>
        /// The provider's settings view for the Screenshot Utilities settings page, or null. The view
        /// must be bound to the same object the provider's GetSettings(false) returns, because that
        /// object gets the edit calls.
        /// </returns>
        public UserControl GetProviderSettingsView() => HasSettingsView
            ? Unwrap(() => (UserControl)_methodInfoGetProviderSettingsView.Invoke(_plugin, null))
            : null;

        public List<GenericItemOption> GetSearchResults(string searchTerm)
        {
            var genericResult = new List<GenericItemOption>();

            var resultString = GetScreenshotSearchResult(_game, searchTerm);

            if (string.IsNullOrEmpty(resultString))
            {
                return genericResult;
            }

            var searchResult = Serialization.FromJson<List<ScreenshotSearchResult>>(resultString);

            if (searchResult == null)
            {
                return genericResult;
            }

            genericResult.AddRange(searchResult);

            return genericResult;
        }

        public async Task<bool> HandleGameStoppedAsync(Game game, CancellationToken cancellationToken)
        {
            if (_methodInfoHandleGameStoppedAsync == null)
            {
                return false;
            }

            return await Invoke(_methodInfoHandleGameStoppedAsync, _handleGameStoppedTakesToken, cancellationToken, game);
        }

        // Providers built against the old interface have no token parameter, so they get called without it.
        private static bool TakesToken(MethodInfo method)
            => method?.GetParameters().LastOrDefault()?.ParameterType == typeof(CancellationToken);

        private Task<bool> Invoke(MethodInfo method, bool takesToken, CancellationToken cancellationToken, params object[] parameters)
        {
            if (takesToken)
            {
                parameters = parameters.Concat(new object[] { cancellationToken }).ToArray();
            }

            return Unwrap(() => (Task<bool>)method.Invoke(_plugin, parameters));
        }

        // Every reflection call goes through here, so callers see the provider's own exception.
        private static T Unwrap<T>(Func<T> call)
        {
            try
            {
                return call();
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <returns>The chosen game identifier, or null if the dialog was cancelled.</returns>
        public string Search(Game game)
        {
            _game = game;

            var searchResult = (ScreenshotSearchResult)API.Instance.Dialogs.ChooseItemWithSearch(
                new List<GenericItemOption>(),
                GetSearchResults,
                _game.Name,
                $"{ResourceProvider.GetString("LOCScreenshotUtilitiesDialogSearchGame")} ({ProviderName})");

            return searchResult?.Identifier;
        }
    }
}
