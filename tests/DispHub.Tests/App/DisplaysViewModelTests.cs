// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows.Threading;
using DispHub.Core.Config;
using DispHub.Platform.Store;
using DispHub.Services;
using DispHub.Tests.Core;
using DispHub.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace DispHub.Tests.App;

[Collection(PreviewTests.Previews)]
public sealed class DisplaysViewModelTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void BuyingPro_UnlocksTheDisplaysPageAtOnce() => PreviewTests.OnSta(() =>
    {
        var license = new FakeLicenseService(startAsPro: false);
        using var app = new AppController(new ConfigStore(_dir.Path), new AppControllerTests.FakeColors(), license, new AppControllerTests.FakeForeground(), NullLogger<AppController>.Instance);
        app.Start(new AppControllerTests.FakeHotkeys());
        app.SetTrial(DateTimeOffset.UtcNow.AddMinutes(-1));
        using var displays = new DisplaysViewModel(app, new NoUpgrade());
        Assert.False(displays.Displays.Single().CanUseDisplayModes);

        license.PurchaseProAsync(0).GetAwaiter().GetResult();
        // The controller hears of the licence through the dispatcher.
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

        Assert.True(displays.Displays.Single().CanUseDisplayModes);
    });

    [Fact]
    public void BrightnessSlider_WhileItMoves_IsNotPulledBack_AndThenShowsWhatTheMonitorHas() => PreviewTests.OnSta(() =>
    {
        var brightness = new AppControllerTests.FakeBrightness();
        using var app = new AppController(new ConfigStore(_dir.Path), new AppControllerTests.FakeColors(), new FakeLicenseService(startAsPro: true), new AppControllerTests.FakeForeground(), NullLogger<AppController>.Instance, brightness: brightness);
        app.Start(new AppControllerTests.FakeHotkeys());
        using var displays = new DisplaysViewModel(app, new NoUpgrade());
        DisplayItem display = displays.Displays.Single();
        Assert.Equal(60, display.Level);

        display.Level = 44;
        display.UpdateLevel(); // the monitor still reports 60
        Assert.Equal(44, display.Level);

        display.Settle();
        Assert.Equal(60, display.Level);

        display.Level = 30;
        brightness.Reads("m1", 30);
        display.UpdateLevel();
        brightness.Reads("m1", 80); // its own buttons, after the move arrived
        display.UpdateLevel();
        Assert.Equal(80, display.Level);
        Assert.Equal([("m1", 44), ("m1", 30)], brightness.Sent);
    });

    [Fact]
    public void ExcludingADisplay_HidesBrightnessSliderAndIgnoresChanges_AndReIncludingRestoresIt() => PreviewTests.OnSta(() =>
    {
        var brightness = new AppControllerTests.FakeBrightness();
        using var app = new AppController(new ConfigStore(_dir.Path), new AppControllerTests.FakeColors(), new FakeLicenseService(startAsPro: true), new AppControllerTests.FakeForeground(), NullLogger<AppController>.Instance, brightness: brightness);
        app.Start(new AppControllerTests.FakeHotkeys());
        using var displays = new DisplaysViewModel(app, new NoUpgrade());
        DisplayItem display = displays.Displays.Single();
        Assert.True(display.HasLevel);

        display.Included = false;

        Assert.False(display.HasLevel);
        Assert.False(display.ShowBatteryRefresh);
        display.Level = 25;
        Assert.Empty(brightness.Sent);

        brightness.Reads("m1", 85);
        display.Included = true;

        Assert.True(display.HasLevel);
        Assert.Equal(85, display.Level);
    });

    [Fact]
    public void StateChanged_UpdatesCardInPlace_WithoutDroppingTheSlider() => PreviewTests.OnSta(() =>
    {
        var brightness = new AppControllerTests.FakeBrightness();
        using var app = new AppController(new ConfigStore(_dir.Path), new AppControllerTests.FakeColors(), new FakeLicenseService(startAsPro: true), new AppControllerTests.FakeForeground(), NullLogger<AppController>.Instance, brightness: brightness);
        app.Start(new AppControllerTests.FakeHotkeys());
        using var displays = new DisplaysViewModel(app, new NoUpgrade());
        DisplayItem before = displays.Displays.Single();

        app.ActivateProfile(app.Config.Profiles[1].Id, ChangeSource.Tray);

        Assert.Same(before, displays.Displays.Single());
    });
}
