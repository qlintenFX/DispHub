// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using DispHub.Core.Color;
using DispHub.Core.Config;
using DispHub.Localization;
using DispHub.Platform;
using DispHub.Platform.Store;
using DispHub.Services;
using DispHub.Tests.Core;
using DispHub.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace DispHub.Tests.App;

[Collection(PreviewTests.Previews)]
public sealed class QuickPanelViewModelTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly TempDirectory _brightnessDir = new();
    private readonly AppController _app;
    private readonly QuickPanelViewModel _panel;

    public QuickPanelViewModelTests()
    {
        _app = new AppController(new ConfigStore(_dir.Path), new AppControllerTests.FakeColors(), new FakeLicenseService(startAsPro: true), new AppControllerTests.FakeForeground(), NullLogger<AppController>.Instance);
        _app.Start(new AppControllerTests.FakeHotkeys());
        _panel = new QuickPanelViewModel(_app);
    }

    public void Dispose()
    {
        _app.Dispose();
        _dir.Dispose();
        _brightnessDir.Dispose();
    }

    [Fact]
    public void HiddenPanel_LeavesItsPreviewsAlone_AndCatchesUpWhenItOpens() => PreviewTests.OnSta(() =>
    {
        Guid night = _app.Config.Profiles[2].Id;

        _app.ActivateProfile(night, ChangeSource.Tray);
        Assert.Empty(_panel.Profiles);

        _panel.IsOpen = true;
        _panel.Refresh();
        Assert.True(_panel.Profiles.Single(p => p.Id == night).IsActive);

        _app.ActivateProfile(_app.Config.Profiles[0].Id, ChangeSource.Tray);
        Assert.True(_panel.Profiles[0].IsActive);
    });

    [Fact]
    public void Screens_NoneWhenNoScreenReportsItsBrightness() => PreviewTests.OnSta(() =>
    {
        _panel.Shown();

        Assert.Empty(_panel.Screens);
        Assert.False(_panel.HasScreens);
    });

    [Fact]
    public void Screens_ShowTheScreensOwnBrightness_AndCallASingleOneScreen() => PreviewTests.OnSta(() =>
    {
        (QuickPanelViewModel panel, _, AppController app) = WithBrightness();
        using (app)
        {
            panel.Shown();

            QuickScreen screen = Assert.Single(panel.Screens);
            Assert.True(panel.HasScreens);
            Assert.Equal("m1", screen.Key);
            Assert.Equal(Loc.Get("Quick_Screen"), screen.Name);
            Assert.Equal(60, screen.Level);
        }
    });

    [Fact]
    public void ScreenSlider_SetsTheScreensOwnBrightness() => PreviewTests.OnSta(() =>
    {
        (QuickPanelViewModel panel, AppControllerTests.FakeBrightness brightness, AppController app) = WithBrightness();
        using (app)
        {
            panel.Shown();

            panel.Screens[0].Level = 35;

            Assert.Equal([("m1", 35)], brightness.Sent);
        }
    });

    [Fact]
    public void ScreenSlider_FollowsTheScreensButtons_WithoutSendingTheLevelBack() => PreviewTests.OnSta(() =>
    {
        (QuickPanelViewModel panel, AppControllerTests.FakeBrightness brightness, AppController app) = WithBrightness();
        using (app)
        {
            panel.Shown();
            QuickScreen screen = panel.Screens[0];

            brightness.Reads("m1", 80);
            panel.Refresh();

            // The same row moves, so a slider being dragged isn't dropped.
            Assert.Same(screen, Assert.Single(panel.Screens));
            Assert.Equal(80, screen.Level);
            Assert.Empty(brightness.Sent);
        }
    });

    [Fact]
    public void ScreenSlider_OnAProfileThatSetsTheScreensBrightness_ChangesTheProfile() => PreviewTests.OnSta(() =>
    {
        (QuickPanelViewModel panel, AppControllerTests.FakeBrightness brightness, AppController app) = WithBrightness();
        using (app)
        {
            Guid standard = app.Config.Profiles[0].Id;
            app.SetProfileMonitorBrightness(standard, 40);
            panel.Shown();

            panel.Screens[0].Level = 70;

            // Switching away and back brings the new level, not the one from before.
            Assert.Equal(70, app.FindProfile(standard)!.MonitorBrightness);
            Assert.Equal(new LevelTarget(standard, 70), brightness.Last!["m1"]);
            Assert.Empty(brightness.Sent);
        }
    });

    [Fact]
    public void ScreenSlider_WhileItMoves_IsNotPulledBackByLevelsFromBefore() => PreviewTests.OnSta(() =>
    {
        (QuickPanelViewModel panel, _, AppController app) = WithBrightness();
        using (app)
        {
            panel.Shown();
            QuickScreen screen = panel.Screens[0];

            screen.Level = 35;
            panel.Refresh(); // the screen still reports 60

            Assert.Equal(35, screen.Level);
        }
    });

    [Fact]
    public void ScreenSlider_GoesBack_WhenTheScreenNeverTakesTheLevel() => PreviewTests.OnSta(() =>
    {
        (QuickPanelViewModel panel, AppControllerTests.FakeBrightness brightness, AppController app) = WithBrightness();
        using (app)
        {
            panel.Shown();
            QuickScreen screen = panel.Screens[0];
            screen.Level = 35;

            screen.Settle(); // it still reports 60 once the move has had its time

            Assert.Equal(60, screen.Level);
            Assert.Equal([("m1", 35)], brightness.Sent);
        }
    });

    [Fact]
    public void ExcludedDisplay_IsHiddenFromQuickPanelScreens() => PreviewTests.OnSta(() =>
    {
        (QuickPanelViewModel panel, _, AppController app) = WithBrightness();
        using (app)
        {
            panel.Shown();
            Assert.Single(panel.Screens);

            app.Config.Monitors["m1"] = new DispHub.Core.Model.MonitorConfig { Name = "Test", Excluded = true };
            app.SettingsChanged();

            Assert.Empty(panel.Screens);
            Assert.False(panel.HasScreens);
        }
    });

    [Fact]
    public void ScreenSlider_EditingProfileBrightness_KeepsProfileTilesInPlace() => PreviewTests.OnSta(() =>
    {
        (QuickPanelViewModel panel, _, AppController app) = WithBrightness();
        using (app)
        {
            Guid standard = app.Config.Profiles[0].Id;
            app.SetProfileMonitorBrightness(standard, 40);
            panel.Shown();
            QuickProfile firstTile = panel.Profiles[0];

            panel.Screens[0].Level = 75;

            Assert.Same(firstTile, panel.Profiles[0]);
        }
    });

    private (QuickPanelViewModel Panel, AppControllerTests.FakeBrightness Brightness, AppController App) WithBrightness()
    {
        var brightness = new AppControllerTests.FakeBrightness();
        var app = new AppController(new ConfigStore(_brightnessDir.Path), new AppControllerTests.FakeColors(), new FakeLicenseService(startAsPro: true), new AppControllerTests.FakeForeground(), NullLogger<AppController>.Instance, brightness: brightness);
        app.Start(new AppControllerTests.FakeHotkeys());
        return (new QuickPanelViewModel(app), brightness, app);
    }

    [Fact]
    public void WarmthSlider_IsAtTheLeft_ForNeutralColours()
    {
        _panel.Warmth = ColorSettings.NeutralTemperatureK;

        Assert.Equal(0, _panel.WarmthLevel);
    }

    [Fact]
    public void WarmthSlider_MovingRight_LowersTheTemperature()
    {
        _panel.WarmthLevel = 2900;

        Assert.Equal(3600, _panel.Warmth);
    }

    [Fact]
    public void WarmthSlider_AtTheRight_IsTheWarmest()
    {
        _panel.WarmthLevel = QuickPanelViewModel.WarmthRange;

        Assert.Equal(QuickPanelViewModel.WarmestK, _panel.Warmth);
    }

    [Fact]
    public void WarmthSlider_Follows_WhenTheTemperatureChanges()
    {
        var changed = new List<string?>();
        ((INotifyPropertyChanged)_panel).PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _panel.Warmth = 4000;

        Assert.Contains(nameof(QuickPanelViewModel.WarmthLevel), changed);
        Assert.Equal(2500, _panel.WarmthLevel);
    }
}
