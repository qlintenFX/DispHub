// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Core.Config;
using DispHub.Localization;
using DispHub.Platform.Shell;
using DispHub.Platform.Store;
using DispHub.Services;
using DispHub.Tests.Core;
using DispHub.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace DispHub.Tests.App;

/// <summary>The bars on the Schedule and Apps pages that say what is part of Pro.</summary>
[Collection(PreviewTests.Previews)]
public sealed class ProHintTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void DuringTheTrial_SaysTheScheduleStopsWhenItEnds() => Pages(owner: false, trialDays: 3, (schedule, apps) =>
    {
        Assert.True(schedule.IsPro);
        Assert.True(schedule.ShowProHint);
        Assert.Equal(Loc.Get("Trial_CardTitle"), schedule.ProHintTitle);
        Assert.Equal(Loc.Get("Schedule_TrialHint"), schedule.ProHintText);
        Assert.True(apps.ShowProHint);
        Assert.Equal(Loc.Get("Trial_CardTitle"), apps.ProHintTitle);
    });

    [Fact]
    public void AfterTheTrial_OffersPro() => Pages(owner: false, trialDays: -1, (schedule, apps) =>
    {
        Assert.False(schedule.IsPro);
        Assert.True(schedule.ShowProHint);
        Assert.Equal("DispHub Pro", schedule.ProHintTitle);
        Assert.Equal(Loc.Get("Schedule_ProHint"), schedule.ProHintText);
        Assert.True(apps.ShowProHint);
        Assert.Equal("DispHub Pro", apps.ProHintTitle);
    });

    [Fact]
    public void ProOwners_SeeNoBar() => Pages(owner: true, trialDays: 3, (schedule, apps) =>
    {
        Assert.False(schedule.ShowProHint);
        Assert.False(apps.ShowProHint);
    });

    [Fact]
    public void LockedOpacity_OffersPro() => PreviewTests.OnSta(() =>
    {
        var license = new FakeLicenseService(startAsPro: false);
        using var app = new AppController(new ConfigStore(_dir.Path), new AppControllerTests.FakeColors(), license, new AppControllerTests.FakeForeground(), NullLogger<AppController>.Instance);
        app.SetTrial(DateTimeOffset.UtcNow.AddDays(-1));
        var upgrade = new NoUpgrade();
        using var settings = new SettingsViewModel(app, new TrialAutostart(), new ThemeService(app), upgrade);

        Assert.False(settings.IsProPanelOpacity);
        settings.UnlockPanelOpacityCommand.Execute(null);
        Assert.Equal(1, upgrade.Offers);
    });

    private void Pages(bool owner, int trialDays, Action<ScheduleViewModel, AppsViewModel> check) => PreviewTests.OnSta(() =>
    {
        var license = new FakeLicenseService(startAsPro: owner);
        using var app = new AppController(new ConfigStore(_dir.Path), new AppControllerTests.FakeColors(), license, new AppControllerTests.FakeForeground(), NullLogger<AppController>.Instance);
        app.SetTrial(DateTimeOffset.UtcNow.AddDays(trialDays));
        var upgrade = new NoUpgrade();
        var price = new ProPrice(license, TimeProvider.System);
        using var schedule = new ScheduleViewModel(app, upgrade, price, TimeProvider.System);
        using var apps = new AppsViewModel(app, upgrade, price);
        check(schedule, apps);
    });
}
