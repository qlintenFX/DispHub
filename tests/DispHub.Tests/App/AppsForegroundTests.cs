// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Core.Config;
using DispHub.Platform.Shell;
using DispHub.Platform.Store;
using DispHub.Services;
using DispHub.Tests.Core;
using DispHub.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace DispHub.Tests.App;

/// <summary>The Apps page's card for the last app in front.</summary>
[Collection(PreviewTests.Previews)]
public sealed class AppsForegroundTests : IDisposable
{
    private const string Game = @"C:\Games\cs2.exe";

    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void OpenedFromTheTaskbar_OffersTheAppUsedBeforeIt() => PreviewTests.OnSta(() =>
    {
        var license = new FakeLicenseService(startAsPro: true);
        var foreground = new AppControllerTests.FakeForeground();
        using var app = new AppController(new ConfigStore(_dir.Path), new AppControllerTests.FakeColors(), license, foreground, NullLogger<AppController>.Instance);
        foreground.Switch(Game);
        app.OnForegroundChanged();
        foreground.Switch(@"C:\Windows\explorer.exe");
        app.OnForegroundChanged();

        var upgrade = new NoUpgrade();
        using var apps = new AppsViewModel(app, upgrade, new ProPrice(license, TimeProvider.System));
        apps.OnShown();
        Assert.Equal(ProgramInfo.DisplayName(Game), apps.ForegroundName);
        Assert.True(apps.CanAddForeground);

        apps.AddForegroundCommand.Execute(null);
        Assert.Equal("cs2.exe", Assert.Single(app.Config.AppRules).Executable);
    });
}
