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

/// <summary>The Apps page's list of programs to make a rule for.</summary>
[Collection(PreviewTests.Previews)]
public sealed class AppPickerTests : IDisposable
{
    private static readonly RunningProgram Browser = new(@"C:\Apps\browser.exe", "Browser", "News - Browser");
    private static readonly InstalledProgram Game = new(@"C:\Games\Starfall\starfall.exe", "Starfall");
    private static readonly InstalledProgram InstalledBrowser = new(Browser.Path, "Browser");

    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void WithoutASearch_ListsOnlyRunningApps() => Picker([Game], apps =>
    {
        Assert.Equal([Browser.Path], apps.RunningApps.Select(a => a.Path));
    });

    [Fact]
    public void ASearch_AlsoFindsInstalledAppsThatArentRunning() => Picker([Game, InstalledBrowser], apps =>
    {
        apps.PickerQuery = "star";
        RunningAppItem game = Assert.Single(apps.RunningApps);
        Assert.Equal(Game.Path, game.Path);
        Assert.Equal("Starfall", game.Name);
        Assert.Equal(Loc.Get("Apps_NotRunning"), game.WindowTitle);

        apps.PickerQuery = "browser"; // running, and installed too: listed once, as running
        Assert.Equal("News - Browser", Assert.Single(apps.RunningApps).WindowTitle);
    });

    [Fact]
    public void ASearch_ShowsAFewInstalledApps() => Picker(
        [.. Enumerable.Range(0, 20).Select(i => new InstalledProgram($@"C:\Games\game{i}.exe", $"Game {i}"))], apps =>
    {
        apps.PickerQuery = "game";
        Assert.Equal(AppsViewModel.MostInstalled, apps.RunningApps.Count);
    });

    [Fact]
    public void AnInstalledAppWithARule_CantBeAddedTwice() => Picker([Game], apps =>
    {
        apps.PickerQuery = "star";
        apps.AddRunningCommand.Execute(apps.RunningApps[0]);

        apps.PickerQuery = "starf";
        Assert.True(Assert.Single(apps.RunningApps).HasRule);
    });

    private void Picker(IReadOnlyList<InstalledProgram> installed, Action<AppsViewModel> check) => PreviewTests.OnSta(() =>
    {
        var license = new FakeLicenseService(startAsPro: true);
        using var app = new AppController(new ConfigStore(_dir.Path), new AppControllerTests.FakeColors(), license, new AppControllerTests.FakeForeground(), NullLogger<AppController>.Instance);
        using var apps = new AppsViewModel(app, new NoUpgrade(), new ProPrice(license, TimeProvider.System));
        apps.ShowPicker([Browser], installed);
        check(apps);
    });
}
