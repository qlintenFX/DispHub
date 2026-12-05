// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;
using DispHub.Core.Color;
using DispHub.Core.Config;
using DispHub.Core.Model;
using DispHub.Platform;
using DispHub.Platform.Shell;
using DispHub.Platform.Store;
using DispHub.Services;
using DispHub.Tests.Core;
using DispHub.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace DispHub.Tests.App;

public sealed class TrayMemoryTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly CountingColors _colors = new();
    private readonly AppControllerTests.FakeForeground _foreground = new();
    private readonly FakeLicenseService _license = new(startAsPro: true);
    private readonly AppController _app;

    public TrayMemoryTests()
    {
        _app = new AppController(new ConfigStore(_dir.Path), _colors, _license, _foreground, NullLogger<AppController>.Instance);
        _app.Start(new AppControllerTests.FakeHotkeys());
    }

    public void Dispose()
    {
        MemoryTrim.Cancel();
        MemoryTrim.SetCanTrim(null);
        _app.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void ForegroundSwitch_BetweenUnmatchedApps_SkipsReEvaluation()
    {
        _app.Config.AppRules.Add(new AppRule { Executable = "cs2.exe", ProfileId = _app.Config.Profiles[1].Id, Enabled = true });
        _app.SettingsChanged();
        int applyCallsAfterSetup = _colors.ApplyCalls;

        _foreground.Switch(@"C:\Program Files\Browser\chrome.exe");
        _app.OnForegroundChanged();
        _foreground.Switch(@"C:\Users\me\AppData\Local\Discord\Discord.exe");
        _app.OnForegroundChanged();

        Assert.Equal(applyCallsAfterSetup, _colors.ApplyCalls);

        // Switching into the matched app applies the rule, and leaving restores the normal profile.
        _foreground.Switch(@"C:\Games\cs2.exe");
        _app.OnForegroundChanged();
        Assert.Equal(_app.Config.Profiles[1].Id, _app.Current!.ProfileId);
        Assert.Equal(applyCallsAfterSetup + 1, _colors.ApplyCalls);

        _foreground.Switch(@"C:\Program Files\Browser\chrome.exe");
        _app.OnForegroundChanged();
        Assert.Equal(_app.Config.Profiles[0].Id, _app.Current.ProfileId);
        Assert.Equal(applyCallsAfterSetup + 2, _colors.ApplyCalls);
    }

    [Fact]
    public void QuickPanelViewModel_Dispose_UnsubscribesAndAllowsCollection()
    {
        WeakReference weak = CreateAndDisposeQuickPanel(_app);

        for (int i = 0; i < 3 && weak.IsAlive; i++)
            ForceCollect();

        Assert.False(weak.IsAlive);
    }

    [Fact]
    public void AppsViewModel_Dispose_StopsReactingToForegroundChanges()
    {
        var upgrade = new NoopUpgrade();
        var apps = new AppsViewModel(_app, upgrade);
        _foreground.Switch("alpha.exe");
        _app.OnForegroundChanged();
        Assert.Equal("alpha", apps.ForegroundName);

        apps.Dispose();
        _foreground.Switch("beta.exe");
        _app.OnForegroundChanged();

        Assert.Equal("alpha", apps.ForegroundName);
    }

    [Fact]
    public void PageViewModels_Dispose_AllowGarbageCollection()
    {
        var theme = new ThemeService(_app);
        var upgrade = new NoopUpgrade();
        WeakReference[] refs = CreateAndDisposeWindowViewModels(_app, _license, upgrade, theme);

        for (int i = 0; i < 3 && refs.Any(r => r.IsAlive); i++)
            ForceCollect();

        Assert.All(refs, r => Assert.False(r.IsAlive));
    }

    [Fact]
    public void ExternalReset_PersistsOnController_ForFutureProfilesViewModels()
    {
        _colors.RaiseExternalReset();
        // Flush the dispatcher invoke queued by AppController.
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
            () => { },
            System.Windows.Threading.DispatcherPriority.Background,
            TestContext.Current.CancellationToken);

        Assert.True(_app.HasExternalReset);
        using var profiles = new ProfilesViewModel(_app, new NoopUpgrade());
        Assert.Contains(profiles.Warnings, w => w.Severity == Wpf.Ui.Controls.InfoBarSeverity.Warning);
    }

    [Fact]
    public void SettingsViewModel_DefersPreviewGallery_UntilShown()
    {
        using var settings = new SettingsViewModel(_app, new TrialAutostart(), new ThemeService(_app));
        Assert.Empty(settings.PreviewPictures);

        settings.OnShown();

        Assert.Equal(DispHub.Controls.ColorPreview.Pictures.Count, settings.PreviewPictures.Count);
        Assert.NotNull(settings.PreviewPicture);
    }

    [Fact]
    public void SettingsViewModel_PreservesLanguageRestartPrompt_AcrossWindowReopens()
    {
        using (var first = new SettingsViewModel(_app, new TrialAutostart(), new ThemeService(_app)))
        {
            first.Language = first.LanguageChoices.First(l => l.Code is not null);
            Assert.True(first.LanguageNeedsRestart);
        }

        using var reopened = new SettingsViewModel(_app, new TrialAutostart(), new ThemeService(_app));
        Assert.True(reopened.LanguageNeedsRestart);
    }

    [Fact]
    public void ThemeService_DefersWindowsThemeChange_WhenNoWindowIsOpen()
    {
        var theme = new ThemeService(_app);
        Assert.False(theme.HasPendingThemeChange);

        theme.OnWindowsThemeChanged();

        Assert.True(theme.HasPendingThemeChange);
    }

    [Fact]
    public void MemoryTrim_RespectsGuardAndCancel()
    {
        MemoryTrim.SetCanTrim(() => false);
        MemoryTrim.Schedule(TimeSpan.FromMinutes(1));
        Assert.False(MemoryTrim.IsPending);

        MemoryTrim.SetCanTrim(() => true);
        MemoryTrim.Schedule(TimeSpan.FromMinutes(1));
        Assert.True(MemoryTrim.IsPending);

        MemoryTrim.Cancel();
        Assert.False(MemoryTrim.IsPending);
    }

    [Fact]
    public void GammaRamp_CopyFrom_CopiesAllChannels()
    {
        GammaRamp source = RampBuilder.Build(new ColorSettings(TemperatureK: 3500, Brightness: -10));
        var copy = new GammaRamp();

        copy.CopyFrom(source);

        Assert.True(source.ApproximatelyEquals(copy, 0));
    }

    private static void ForceCollect()
    {
#pragma warning disable S1215 // Intentional GC in a WeakReference leak test.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
#pragma warning restore S1215
        GC.WaitForPendingFinalizers();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateAndDisposeQuickPanel(AppController app)
    {
        var vm = new QuickPanelViewModel(app);
        vm.Dispose();
        return new WeakReference(vm);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] CreateAndDisposeWindowViewModels(AppController app, ILicenseService license, IUpgradeService upgrade, ThemeService theme)
    {
        var home = new HomeViewModel(app, license, upgrade, TimeProvider.System);
        var profiles = new ProfilesViewModel(app, upgrade);
        var schedule = new ScheduleViewModel(app, upgrade, TimeProvider.System);
        var apps = new AppsViewModel(app, upgrade);
        var displays = new DisplaysViewModel(app, upgrade);
        var settings = new SettingsViewModel(app, new TrialAutostart(), theme);
        var about = new AboutViewModel(app, license, upgrade);
        var main = new MainViewModel(home, profiles, schedule, apps, displays, settings, about, app, license, upgrade);

        WeakReference[] refs =
        [
            new(home), new(profiles), new(schedule), new(apps),
            new(displays), new(settings), new(about), new(main),
        ];

        main.Dispose();
        home.Dispose();
        profiles.Dispose();
        schedule.Dispose();
        apps.Dispose();
        displays.Dispose();
        settings.Dispose();
        about.Dispose();
        DispHub.Controls.ColorPreview.ClearCache();
        AppIcons.ClearCache();
        return refs;
    }

    private sealed class CountingColors : IColorApplier
    {
        public int ApplyCalls { get; private set; }
        public IReadOnlyList<MonitorStatus> Monitors => [];
        public event EventHandler? StatusChanged
        {
            add { /* Unused in this test fake. */ }
            remove { /* Unused in this test fake. */ }
        }

        public event EventHandler? ExternalResetDetected;

        public void RaiseExternalReset() => ExternalResetDetected?.Invoke(this, EventArgs.Empty);
        public void Start() { }
        public void Apply(MonitorTargets targets) => ApplyCalls++;
        public void RefreshDisplays() { }
        public void Reapply() { }
        public bool RestoreAll(TimeSpan timeout) => true;
        public void Dispose() { }
    }

    private sealed class NoopUpgrade : IUpgradeService
    {
        public void ShowUpgrade(string feature) { }
        public Task PurchaseAsync() => Task.CompletedTask;
        public Task ShowTrialEndedAsync(int appSwitches, int scheduleSwitches) => Task.CompletedTask;
        public Task RateAsync() => Task.CompletedTask;
        public Task<bool> TipAsync(string offerToken) => Task.FromResult(false);
    }
}
