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

    private static ScreenshotProviderPlugin WithView(ISettings settings) => new(new ViewProvider(settings));

    [Fact]
    public void EveryProviderWithAViewGetsTheCall()
    {
        var first = new FakeSettings();
        var second = new FakeSettings();

        ScreenshotUtilitiesSettingsViewModel.ForEachProviderSettings([WithView(first), WithView(second)], s => s.EndEdit(), "EndEdit");

        Assert.Equal(["EndEdit"], first.Calls);
        Assert.Equal(["EndEdit"], second.Calls);
    }

    [Fact]
    public void AThrowingProviderDoesNotStopTheOthers()
    {
        var throwing = new FakeSettings(throws: true);
        var other = new FakeSettings();

        ScreenshotUtilitiesSettingsViewModel.ForEachProviderSettings([WithView(throwing), WithView(other)], s => s.BeginEdit(), "BeginEdit");

        Assert.Equal(["BeginEdit"], throwing.Calls);
        Assert.Equal(["BeginEdit"], other.Calls);
    }

    [Fact]
    public void AProviderWithoutAViewIsNotCalled()
    {
        var settings = new FakeSettings();
        var provider = new ScreenshotProviderPlugin(new NoViewProvider(settings));

        ScreenshotUtilitiesSettingsViewModel.ForEachProviderSettings([provider], s => s.CancelEdit(), "CancelEdit");

        Assert.False(provider.HasSettingsView);
        Assert.Empty(settings.Calls);
    }

    [Fact]
    public void AProviderWithAViewButNoSettingsIsSkipped()
    {
        var provider = WithView(null);
        var called = false;

        ScreenshotUtilitiesSettingsViewModel.ForEachProviderSettings([provider], _ => called = true, "EndEdit");

        Assert.True(provider.HasSettingsView);
        Assert.False(called);
    }

    [Fact]
    public void VerifyIsFalseIfAnyProviderIsInvalidAndCombinesTheErrors()
    {
        var errors = new List<string>();

        var valid = ScreenshotUtilitiesSettingsViewModel.VerifyProviderSettings(
            [WithView(new FakeSettings()), WithView(new FakeSettings(false, false, "a")), WithView(new FakeSettings(false, false, "b"))], errors);

        Assert.False(valid);
        Assert.Equal(["a", "b"], errors);
    }

    [Fact]
    public void VerifyIsTrueWhenEveryProviderIsValidOrThrows()
    {
        var errors = new List<string>();
        var after = new FakeSettings();

        var valid = ScreenshotUtilitiesSettingsViewModel.VerifyProviderSettings([WithView(new FakeSettings(throws: true)), WithView(after)], errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Equal(["VerifySettings"], after.Calls);
    }
}
