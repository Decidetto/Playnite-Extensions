using KNARZhelper;
using Playnite.SDK;
using Playnite.SDK.Data;
using ScreenshotUtilities.Models;
using System.Collections.Generic;
using System.Linq;

namespace ScreenshotUtilities
{
    public class ScreenshotUtilitiesSettingsViewModel : ObservableObject, ISettings
    {
        private readonly ScreenshotUtilities plugin;
        private object selectedProviderSetting;
        private Settings settings;

        public ScreenshotUtilitiesSettingsViewModel(ScreenshotUtilities plugin)
        {
            // Injecting your plugin instance is required for Save/Load method because Playnite
            // saves data to a location based on what plugin requested the operation.
            this.plugin = plugin;

            // Load saved settings.
            var savedSettings = plugin.LoadPluginSettings<Settings>();

            // LoadPluginSettings returns null if no saved data is available.
            Settings = savedSettings ?? new Settings();
        }

        public object SelectedProviderSetting
        {
            get => selectedProviderSetting;
            set => SetValue(ref selectedProviderSetting, value);
        }

        public Settings Settings
        {
            get => settings;
            set
            {
                settings = value;
                OnPropertyChanged();
            }
        }

        private Settings EditingClone { get; set; }

        public void BeginEdit()
        {
            // Code executed when settings view is opened and user starts editing values.
            EditingClone = Serialization.GetClone(Settings);

            if (!plugin.ProvidersInitialized)
            {
                ScreenshotActions.InitializeProviders(plugin);
            }

            if (Settings.ProviderSettings.Count == 0)
            {
                return;
            }

            Settings.ProviderSettings.ForEach(ps => ps.Value.IsLocal = plugin.ScreenshotProviders.Any(sp => sp.ProviderName == ps.Key && sp.IsLocalProvider));

            Settings.ProviderSettings = Settings.ProviderSettings.OrderBy(p => p.Value.SortOrder).ThenBy(p => p.Key).ToDictionary(p => p.Key, p => p.Value);

            SelectedProviderSetting = Settings.ProviderSettings.First();
        }

        public void CancelEdit() =>
            // Code executed when user decides to cancel any changes made since BeginEdit was
            // called. This method should revert any changes made to Option1 and Option2.
            Settings = EditingClone;

        public void EndEdit() =>
            // Code executed when user decides to confirm changes made since BeginEdit was called.
            // This method should save settings made to Option1 and Option2.
            plugin.SavePluginSettings(Settings);

        public bool VerifySettings(out List<string> errors)
        {
            // Code execute when user decides to confirm changes made since BeginEdit was called.
            // Executed before EndEdit is called and EndEdit is not called if false is returned.
            // List of errors is presented to user if verification fails.
            errors = new List<string>();
            return true;
        }
    }
}
