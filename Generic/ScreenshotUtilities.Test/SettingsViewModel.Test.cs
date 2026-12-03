using Playnite.SDK;
using Playnite.SDK.Plugins;
using ScreenshotUtilities.Models;
using System;
using System.Collections.Generic;
using System.Windows.Controls;
using Xunit;

namespace ScreenshotUtilities.Test;

public class SettingsViewModelTest
{
    private sealed class FakeSettings(bool valid = true, bool throws = false, params string[] errors) : ISettings
    {
        public List<string> Calls { get; } = [];

        public void BeginEdit() => Record(nameof(BeginEdit));
        public void CancelEdit() => Record(nameof(CancelEdit));
        public void EndEdit() => Record(nameof(EndEdit));

        public bool VerifySettings(out List<string> verifyErrors)
        {
            Record(nameof(VerifySettings));
            verifyErrors = [.. errors];
            return valid;
        }

        private void Record(string call)
        {
            Calls.Add(call);
            if (throws)
            {
                throw new InvalidOperationException($"{call} failed");
            }
        }
    }

    public class ViewProvider(ISettings settings) : GenericPlugin(null)
    {
        public override Guid Id { get; } = Guid.NewGuid();
        public string ProviderName => "WithView";

        public override ISettings GetSettings(bool firstRunSettings) => settings;

        // Never called here: creating a UserControl needs an STA thread.
        public UserControl GetProviderSettingsView() => throw new InvalidOperationException("not in tests");
    }

    public class NoViewProvider(ISettings settings) : GenericPlugin(null)
    {
        public override Guid Id { get; } = Guid.NewGuid();

        public override ISettings GetSettings(bool firstRunSettings) => settings;
    }

    // Returns a new settings object from every GetSettings call.
    public class FreshSettingsProvider() : GenericPlugin(null)
    {
        public override Guid Id { get; } = Guid.NewGuid();
        public List<ISettings> Created { get; } = [];

        public override ISettings GetSettings(bool firstRunSettings)
        {
            var settings = new FakeSettings();
            Created.Add(settings);
            return settings;
        }

        public UserControl GetProviderSettingsView() => throw new InvalidOperationException("not in tests");
    }

    public class ThrowingSettingsProvider() : GenericPlugin(null)
    {
        public override Guid Id { get; } = Guid.NewGuid();

        public override ISettings GetSettings(bool firstRunSettings) => throw new InvalidOperationException("no settings");

        public UserControl GetProviderSettingsView() => throw new InvalidOperationException("not in tests");
    }

    private static ScreenshotProviderPlugin WithView(ISettings settings) => new(new ViewProvider(settings));

    private static List<KeyValuePair<ScreenshotProviderPlugin, ISettings>> Capture(params ScreenshotProviderPlugin[] providers)
        => ScreenshotUtilitiesSettingsViewModel.CaptureProviderSettings(providers);

    [Fact]
    public void EveryProviderWithAViewGetsTheCall()
    {
        var first = new FakeSettings();
        var second = new FakeSettings();

        ScreenshotUtilitiesSettingsViewModel.ForEachProviderSettings(Capture(WithView(first), WithView(second)), s => s.EndEdit(), "EndEdit");

        Assert.Equal(["EndEdit"], first.Calls);
        Assert.Equal(["EndEdit"], second.Calls);
    }

    [Fact]
    public void AThrowingProviderDoesNotStopTheOthers()
    {
        var throwing = new FakeSettings(throws: true);
        var other = new FakeSettings();

        ScreenshotUtilitiesSettingsViewModel.ForEachProviderSettings(Capture(WithView(throwing), WithView(other)), s => s.BeginEdit(), "BeginEdit");

        Assert.Equal(["BeginEdit"], throwing.Calls);
        Assert.Equal(["BeginEdit"], other.Calls);
    }

    [Fact]
    public void AProviderWithoutAViewIsNotCaptured()
    {
        var provider = new ScreenshotProviderPlugin(new NoViewProvider(new FakeSettings()));

        Assert.False(provider.HasSettingsView);
        Assert.Empty(Capture(provider));
    }

    [Fact]
    public void AProviderWithAViewButNoSettingsIsNotCaptured()
    {
        var provider = WithView(null);

        Assert.True(provider.HasSettingsView);
        Assert.Empty(Capture(provider));
    }

    [Fact]
    public void AProviderWhoseSettingsThrowIsSkippedAndTheOthersAreCaptured()
    {
        var other = new FakeSettings();

        var captured = Capture(new ScreenshotProviderPlugin(new ThrowingSettingsProvider()), WithView(other));

        Assert.Same(other, Assert.Single(captured).Value);
    }

    [Fact]
    public void EveryEditCallReachesTheSettingsCapturedOnce()
    {
        var plugin = new FreshSettingsProvider();
        var captured = Capture(new ScreenshotProviderPlugin(plugin));

        ScreenshotUtilitiesSettingsViewModel.ForEachProviderSettings(captured, s => s.BeginEdit(), "BeginEdit");
        ScreenshotUtilitiesSettingsViewModel.ForEachProviderSettings(captured, s => s.CancelEdit(), "CancelEdit");
        ScreenshotUtilitiesSettingsViewModel.VerifyProviderSettings(captured, []);
        ScreenshotUtilitiesSettingsViewModel.ForEachProviderSettings(captured, s => s.EndEdit(), "EndEdit");

        var settings = (FakeSettings)Assert.Single(plugin.Created);
        Assert.Equal(["BeginEdit", "CancelEdit", "VerifySettings", "EndEdit"], settings.Calls);
    }

    [Fact]
    public void VerifyIsFalseIfAnyProviderIsInvalidAndCombinesTheErrors()
    {
        var errors = new List<string>();

        var valid = ScreenshotUtilitiesSettingsViewModel.VerifyProviderSettings(
            Capture(WithView(new FakeSettings()), WithView(new FakeSettings(false, false, "a")), WithView(new FakeSettings(false, false, "b"))), errors);

        Assert.False(valid);
        Assert.Equal(["a", "b"], errors);
    }

    [Fact]
    public void VerifyIsTrueWhenEveryProviderIsValidOrThrows()
    {
        var errors = new List<string>();
        var after = new FakeSettings();

        var valid = ScreenshotUtilitiesSettingsViewModel.VerifyProviderSettings(Capture(WithView(new FakeSettings(throws: true)), WithView(after)), errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Equal(["VerifySettings"], after.Calls);
    }
}
