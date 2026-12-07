// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DispHub.Localization;
using DispHub.Platform;
using DispHub.Platform.Store;
using DispHub.Services;

namespace DispHub.ViewModels;

public sealed partial class AboutViewModel : PageViewModel
{
#pragma warning disable S1075 // Public project repository URL for links in the desktop app.
    public const string RepositoryUrl = "https://github.com/qlintenFX/DispHub";
#pragma warning restore S1075

    private readonly AppController _app;
    private readonly ILicenseService _license;
    private readonly IUpgradeService _upgrade;

    public AboutViewModel(AppController app, ILicenseService license, IUpgradeService upgrade, ProPrice price)
        : base(Loc.Get("Nav_About"), Wpf.Ui.Controls.SymbolRegular.Info24)
    {
        _app = app;
        Price = price;
        _license = license;
        _upgrade = upgrade;
        Events.On(h => _app.LicenceChanged += h, h => _app.LicenceChanged -= h, (_, _) => RefreshLicense());
        RefreshLicense();
    }

    public static string Version { get; } =
        typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "1.0.0";

    [ObservableProperty]
    public partial string Edition { get; set; } = "";

    [ObservableProperty]
    public partial bool CanUpgrade { get; set; }

    public ProPrice Price { get; }

    /// <summary>The tips the Store offers, with their local prices; empty outside the Store build.</summary>
    public ObservableCollection<TipOption> Tips { get; } = [];

    [ObservableProperty]
    public partial bool HasTips { get; set; }

    /// <summary>A tip just went through.</summary>
    [ObservableProperty]
    public partial bool Thanked { get; set; }

    // Tips are for people who already own Pro: before that, Get Pro is the one thing to buy here.
    public override void OnShown()
    {
        if (Tips.Count == 0 && _license.IsPro)
            _ = LoadTipsAsync();
    }

    private async Task LoadTipsAsync()
    {
        IReadOnlyList<TipOption> tips = await _license.GetTipsAsync();
        Tips.Clear();
        foreach (TipOption tip in tips)
            Tips.Add(tip);
        HasTips = Tips.Count > 0;
    }

    [RelayCommand]
    private async Task Tip(TipOption tip)
    {
        if (await _upgrade.TipAsync(tip.OfferToken))
            Thanked = true;
    }

    /// <summary>Diagnostics were just copied: the button says so for a moment.</summary>
    [ObservableProperty]
    public partial bool Copied { get; set; }

    [RelayCommand]
    private Task Upgrade() => _upgrade.PurchaseAsync();

    /// <summary>A Microsoft Store build, which can be rated in the Store.</summary>
    public bool CanRate => _license.CanPurchase;

    [RelayCommand]
    private Task Rate() => _upgrade.RateAsync();

    [RelayCommand]
    private static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    [RelayCommand]
    private static void OpenLogs()
    {
        System.IO.Directory.CreateDirectory(AppPaths.LogDirectory);
        Process.Start(new ProcessStartInfo(AppPaths.LogDirectory) { UseShellExecute = true });
    }

    [RelayCommand]
    private void CopyDiagnostics()
    {
        Clipboard.SetText(Diagnostics.Describe(_app.Monitors, Version));
        _ = FlashCopiedAsync();
    }

    private async Task FlashCopiedAsync()
    {
        Copied = true;
        await Task.Delay(TimeSpan.FromSeconds(2));
        Copied = false;
    }

    private void RefreshLicense()
    {
        Edition = _license.IsPro
            ? Loc.Get(_license.CanPurchase ? "About_EditionPro" : "About_EditionAll")
            : Loc.Get(_app.InTrial ? "About_EditionTrial" : "About_EditionFree");
        CanUpgrade = _license.CanPurchase && !_license.IsPro;
    }
}
