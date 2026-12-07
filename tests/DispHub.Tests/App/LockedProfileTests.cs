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

[Collection(PreviewTests.Previews)]
public sealed class LockedProfileTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void ClickingAProfileKeptForPro_OpensItWithANoteInsteadOfTheOffer() => PreviewTests.OnSta(() =>
    {
        var license = new FakeLicenseService(startAsPro: false);
        using var app = new AppController(new ConfigStore(_dir.Path), new AppControllerTests.FakeColors(), license, new AppControllerTests.FakeForeground(), NullLogger<AppController>.Instance);
        // Made during the trial, then the trial ended: the last one is past the free profiles.
        app.SetTrial(DateTimeOffset.UtcNow.AddDays(1));
        while (app.Config.Profiles.Count <= FeatureGate.FreeProfileLimit)
            app.AddProfile();
        app.SetTrial(DateTimeOffset.UtcNow.AddMinutes(-1));
        var upgrade = new NoUpgrade();
        using var profiles = new ProfilesViewModel(app, upgrade, new ProPrice(license, TimeProvider.System));

        ProfileItemViewModel kept = profiles.Profiles[FeatureGate.FreeProfileLimit];
        profiles.SelectedProfile = kept;
        profiles.Pick(kept);

        Assert.True(kept.IsLocked);
        Assert.True(profiles.Editor.IsLocked);
        Assert.Equal(0, upgrade.Offers);

        profiles.SelectedProfile = profiles.Profiles[0];
        Assert.False(profiles.Editor.IsLocked);
    });
}
