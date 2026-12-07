// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Core.Config;
using DispHub.Core.Licensing;
using DispHub.Platform.Store;
using DispHub.Services;
using DispHub.Tests.Core;
using DispHub.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace DispHub.Tests.App;

/// <summary>Switching profile from the card at the top of Home.</summary>
[Collection(PreviewTests.Previews)]
public sealed class HomeViewModelTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly FakeLicenseService _license = new(startAsPro: true);
    private readonly AppController _app;

    public HomeViewModelTests()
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
    public void ProfileButton_SwitchesTheProfile_AndLightsTheOneOnScreen() => PreviewTests.OnSta(() =>
    {
        using HomeViewModel home = Home();
        Guid night = _app.Config.Profiles[2].Id;
        HomeProfile first = home.Profiles[0];
        Assert.True(first.IsActive);

        home.ActivateCommand.Execute(home.Profiles[2]);

        Assert.Equal(night, _app.Current?.ProfileId);
        Assert.True(home.Profiles[2].IsActive);
        Assert.False(first.IsActive);
        // The same buttons, so the one just pressed keeps the keyboard focus.
        Assert.Same(first, home.Profiles[0]);
    });

    [Fact]
    public void ProfileButtons_HiddenWhileTheCardAsksToTurnSomethingOn() => PreviewTests.OnSta(() =>
    {
        using HomeViewModel home = Home();
        Assert.True(home.ShowProfiles);

        _app.SetOn(false, ChangeSource.Tray);
        Assert.False(home.ShowProfiles);

        _app.SetOn(true, ChangeSource.Tray);
        _app.SetProfilesOn(false, ChangeSource.Tray);
        Assert.False(home.ShowProfiles);

        _app.SetProfilesOn(true, ChangeSource.Tray);
        Assert.True(home.ShowProfiles);
    });

    [Fact]
    public void ProfileButtons_TheFirstFour_OrTheFreeOnesAfterTheTrial() => PreviewTests.OnSta(() =>
    {
        using var dir = new TempDirectory();
        var license = new FakeLicenseService(startAsPro: false);
        using var app = new AppController(new ConfigStore(dir.Path), new AppControllerTests.FakeColors(), license, new AppControllerTests.FakeForeground(), NullLogger<AppController>.Instance);
        app.Start(new AppControllerTests.FakeHotkeys());
        app.SetTrial(DateTimeOffset.UtcNow.AddDays(3));
        app.AddProfile(name: "Reading");
        app.AddProfile(name: "Films");
        using HomeViewModel home = Home(app, license);

        Assert.Equal(app.Config.Profiles.Take(HomeViewModel.MostProfiles).Select(p => p.Name), home.Profiles.Select(p => p.Name));

        app.SetTrial(DateTimeOffset.UtcNow.AddDays(-1));
        Assert.Equal(app.Config.Profiles.Take(FeatureGate.FreeProfileLimit).Select(p => p.Name), home.Profiles.Select(p => p.Name));
    });

    private HomeViewModel Home() => Home(_app, _license);

    private static HomeViewModel Home(AppController app, FakeLicenseService license)
    {
        var home = new HomeViewModel(app, license, new NoUpgrade(), new ProPrice(license, TimeProvider.System), TimeProvider.System);
        home.OnShown();
        return home;
    }
}
