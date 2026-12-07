// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using DispHub.Controls;
using DispHub.Core.Config;
using DispHub.Localization;
using DispHub.Platform.Shell;
using DispHub.Platform.Store;
using DispHub.Services;
using DispHub.Tests.Core;
using DispHub.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace DispHub.Tests.App;

/// <summary>
/// The main window's pages live only while it's open: once closed, nothing that stays in the notification area may
/// still hold them, or they'd stay in memory and keep updating at every profile switch.
/// </summary>
[Collection(PreviewTests.Previews)]
public sealed class MainWindowPagesTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly AppController _app;
    private readonly FakeLicenseService _license = new(startAsPro: true);

    public MainWindowPagesTests()
    {
        _app = new AppController(new ConfigStore(_dir.Path), new AppControllerTests.FakeColors(), _license, new AppControllerTests.FakeForeground(), NullLogger<AppController>.Instance);
        _app.Start(new AppControllerTests.FakeHotkeys());
    }

    public void Dispose()
    {
        _app.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void ClosedWindowPages_LetGoOfTheControllerAndLicence() => PreviewTests.OnSta(() =>
    {
        var theme = new ThemeService(_app);
        var upgrade = new NoUpgrade();
        var price = new ProPrice(_license, TimeProvider.System);
        Dictionary<string, int> before = Handlers(_app, _license);

        PageViewModel[] pages =
        [
            new HomeViewModel(_app, _license, upgrade, price, TimeProvider.System),
            new ProfilesViewModel(_app, upgrade, price),
            new ScheduleViewModel(_app, upgrade, price, TimeProvider.System),
            new AppsViewModel(_app, upgrade, price),
            new DisplaysViewModel(_app, upgrade),
            new SettingsViewModel(_app, new TrialAutostart(), theme, upgrade),
            new AboutViewModel(_app, _license, upgrade, price),
        ];
        var main = new MainViewModel(
            (HomeViewModel)pages[0], (ProfilesViewModel)pages[1], (ScheduleViewModel)pages[2], (AppsViewModel)pages[3],
            (DisplaysViewModel)pages[4], (SettingsViewModel)pages[5], (AboutViewModel)pages[6], _app, _license, upgrade, price);
        Assert.NotEqual(before, Handlers(_app, _license));

        main.Dispose();
        foreach (PageViewModel page in pages)
            page.Dispose();

        Assert.Equal(before, Handlers(_app, _license));
    });

    [Fact]
    public void Home_ShowsItsProCardOnlyWhileTheNavigationHasNone() => PreviewTests.OnSta(() =>
    {
        var license = new FakeLicenseService(startAsPro: false);
        using var app = new AppController(new ConfigStore(_dir.Path), new AppControllerTests.FakeColors(), license, new AppControllerTests.FakeForeground(), NullLogger<AppController>.Instance);
        var upgrade = new NoUpgrade();
        var price = new ProPrice(license, TimeProvider.System);
        var home = new HomeViewModel(app, license, upgrade, price, TimeProvider.System);
        var about = new AboutViewModel(app, license, upgrade, price);
        using var main = new MainViewModel(
            home, new ProfilesViewModel(app, upgrade, price), new ScheduleViewModel(app, upgrade, price, TimeProvider.System), new AppsViewModel(app, upgrade, price),
            new DisplaysViewModel(app, upgrade), new SettingsViewModel(app, new TrialAutostart(), new ThemeService(app), upgrade), about, app, license, upgrade, price);

        Assert.True(main.ShowUpgradeCard);
        Assert.False(home.ShowProCard);

        main.SetNarrow(true);
        Assert.True(home.ShowProCard);
    });

    [Fact]
    public void Settings_DecodesThePhotosOnlyOnceShown() => PreviewTests.OnSta(() =>
    {
        using var settings = new SettingsViewModel(_app, new TrialAutostart(), new ThemeService(_app), new NoUpgrade());
        Assert.Empty(settings.PreviewPictures);

        settings.OnShown();

        Assert.Equal(ColorPreview.Pictures.Count, settings.PreviewPictures.Count);
        Assert.Equal(ColorPreview.Picture, settings.PreviewPicture?.Id);
    });

    [Fact]
    public void LanguageNotice_IsStillThereWhenTheWindowReopens() => PreviewTests.OnSta(() =>
    {
        var theme = new ThemeService(_app);
        _app.Config.Ui.Language = Loc.Preference;
        using (var settings = new SettingsViewModel(_app, new TrialAutostart(), theme, new NoUpgrade()))
        {
            Assert.False(settings.LanguageNeedsRestart);
            settings.Language = settings.LanguageChoices.First(l => l.Code != Loc.Preference);
            Assert.True(settings.LanguageNeedsRestart);
        }

        using var reopened = new SettingsViewModel(_app, new TrialAutostart(), theme, new NoUpgrade());
        Assert.True(reopened.LanguageNeedsRestart);
        reopened.Language = reopened.LanguageChoices.First(l => l.Code == Loc.Preference);
        Assert.False(reopened.LanguageNeedsRestart);
    });

    [Fact]
    public void Subscriptions_TakeTheirHandlersOff()
    {
        int calls = 0;
        EventHandler? plain = null;
        EventHandler<int>? typed = null;
        var events = new Subscriptions();
        events.On(h => plain += h, h => plain -= h, (_, _) => calls++);
        events.On<int>(h => typed += h, h => typed -= h, (_, n) => calls += n);

        plain?.Invoke(this, EventArgs.Empty);
        typed?.Invoke(this, 10);
        events.Dispose();

        Assert.Equal(11, calls);
        Assert.Null(plain);
        Assert.Null(typed);
    }

    /// <summary>How many handlers each event of the controller and the licence has.</summary>
    private static Dictionary<string, int> Handlers(params object[] sources)
    {
        var counts = new Dictionary<string, int>();
        foreach (object source in sources)
        {
            foreach (FieldInfo field in source.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
            {
                if (typeof(Delegate).IsAssignableFrom(field.FieldType))
                    counts[source.GetType().Name + "." + field.Name] = (field.GetValue(source) as Delegate)?.GetInvocationList().Length ?? 0;
            }
        }
        return counts;
    }
}
