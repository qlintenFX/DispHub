// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DispHub.Core.Model;
using DispHub.Localization;
using DispHub.Platform;
using DispHub.Platform.Displays;
using DispHub.Platform.Gamma;
using DispHub.Services;

namespace DispHub.ViewModels;

/// <summary>Every connected display: what's on it, any problem worth knowing, and whether DispHub changes it.</summary>
public sealed partial class DisplaysViewModel : PageViewModel
{
    private readonly AppController _app;
    private readonly IUpgradeService _upgrade;

    public DisplaysViewModel(AppController app, IUpgradeService upgrade)
        : base(Loc.Get("Nav_Displays"), Wpf.Ui.Controls.SymbolRegular.Desktop24)
    {
        _app = app;
        _upgrade = upgrade;
        Events.On(h => _app.MonitorsChanged += h, h => _app.MonitorsChanged -= h, (_, _) => Load());
        Events.On(h => _app.ModeAbilitiesChanged += h, h => _app.ModeAbilitiesChanged -= h, (_, _) => Load());
        Events.On<ChangeSource>(h => _app.StateChanged += h, h => _app.StateChanged -= h, (_, _) => Load());
        Events.On(h => _app.PowerChanged += h, h => _app.PowerChanged -= h, (_, _) => Load());
        // Buying Pro here, or the trial ending, unlocks or locks the refresh rate rows at once.
        Events.On(h => _app.LicenceChanged += h, h => _app.LicenceChanged -= h, (_, _) => Load());
        Events.On(h => _app.DisplayModeChanged += h, h => _app.DisplayModeChanged -= h, (_, _) =>
        {
            foreach (DisplayItem item in Displays)
                item.RefreshMode();
        });
        Events.On(h => _app.MonitorLevelsChanged += h, h => _app.MonitorLevelsChanged -= h, (_, _) =>
        {
            foreach (DisplayItem item in Displays)
                item.UpdateLevel();
        });
        Events.On<string>(h => _app.MonitorWriteFinished += h, h => _app.MonitorWriteFinished -= h, (_, key) =>
        {
            if (Displays.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase)) is { } item)
                item.OnWriteFinished();
        });
        Load();
    }

    public ObservableCollection<DisplayItem> Displays { get; } = [];

    public override void OnShown()
    {
        Load();
        // A monitor's own buttons may have changed its brightness; the sliders follow once it has been read.
        _app.RereadMonitorLevels();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (DisplayItem item in Displays)
                item.Stop();
        }
        base.Dispose(disposing);
    }

    private void Load()
    {
        IReadOnlyList<MonitorStatus> monitors = _app.Monitors;
        if (monitors.Select(m => m.Monitor.Key).SequenceEqual(Displays.Select(d => d.Key), StringComparer.OrdinalIgnoreCase))
        {
            // Same displays: update cards in place so an active brightness drag is never dropped.
            for (int i = 0; i < monitors.Count; i++)
                Displays[i].Refresh(monitors[i]);
            return;
        }
        foreach (DisplayItem item in Displays)
            item.Stop();
        Displays.Clear();
        foreach (MonitorStatus status in monitors)
            Displays.Add(new DisplayItem(_app, status, _upgrade));
    }
}

public sealed partial class DisplayItem : LevelSlider
{
    private readonly AppController _app;
    private readonly IUpgradeService _upgrade;
    private readonly string _key;
    private string _deviceName;
    private string _mode = "";
    private bool _syncing;

    public DisplayItem(AppController app, MonitorStatus status, IUpgradeService upgrade)
    {
        _app = app;
        _upgrade = upgrade;
        _key = status.Monitor.Key;
        _deviceName = status.Monitor.DeviceName;
        Name = status.Monitor.Name;
        IsPrimary = status.Monitor.IsPrimary;
        Refresh(status);
    }

    internal string Key => _key;

    // What screen readers say for the display's row.
    public override string ToString() => Name;

    public string Name { get; }
    public bool IsPrimary { get; }

    /// <summary>A laptop screen with a lower refresh rate to save battery.</summary>
    [ObservableProperty] public partial bool HasBatteryRefresh { get; set; }

    /// <summary>The battery refresh rate option is shown only while DispHub controls this display.</summary>
    [ObservableProperty] public partial bool ShowBatteryRefresh { get; set; }

    [ObservableProperty] public partial string BatteryRefreshText { get; set; } = "";

    [ObservableProperty] public partial bool CanUseDisplayModes { get; set; }

    private bool _lowRefreshOnBattery;

    public bool LowRefreshOnBattery
    {
        get => _lowRefreshOnBattery;
        set
        {
            if (SetProperty(ref _lowRefreshOnBattery, value) && !_syncing)
                _app.SetLowRefreshOnBattery(_key, value);
        }
    }

    [RelayCommand]
    private void UnlockBatteryRefresh() => _upgrade.ShowUpgrade(Loc.Get("Upgrade_DisplayModes"));

    /// <summary>The monitor's own brightness can be set over DDC/CI and DispHub controls this display.</summary>
    [ObservableProperty] public partial bool HasLevel { get; set; }

    protected override bool CanSend => Included;

    protected override int? Reported => _app.MonitorLevels.TryGetValue(_key, out int level) ? level : null;

    protected override void Send(int level) => _app.SetMonitorLevel(_key, level);

    /// <summary>Updates all fields of this display card in place without recreating the slider.</summary>
    public void Refresh(MonitorStatus status)
    {
        _syncing = true;
        try
        {
            MonitorInfo monitor = status.Monitor;
            _deviceName = monitor.DeviceName;
            _mode = ReadMode(_deviceName);
            IsHdr = status.State == MonitorColorState.Hdr;
            IsLimited = status.State == MonitorColorState.Limited;
            NoVibrance = !status.SupportsVibrance;
            bool included = !(_app.Config.Monitors.TryGetValue(_key, out MonitorConfig? config) && config.Excluded);
            Included = included;

            // Laptop screens, as laptop makers' own apps do: desktops are on mains power.
            IReadOnlyList<int> rates = monitor.IsInternal && _app.ModeAbilities.TryGetValue(_key, out ModeAbilities? abilities)
                ? abilities.RefreshRates
                : [];
            int? low = RefreshRates.Pick(rates, RefreshChoice.Lowest);
            HasBatteryRefresh = low is not null && low != RefreshRates.Pick(rates, RefreshChoice.Highest);
            BatteryRefreshText = low is { } hz ? Loc.Format("Displays_LowRefreshOnBattery", hz) : "";
            CanUseDisplayModes = _app.Features.DisplayModes;
            LowRefreshOnBattery = config?.LowRefreshOnBattery == true;
            UpdateBatteryRefresh();
            UpdateSummary();
            UpdateLevel();
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>Refreshes the resolution and refresh-rate label after a display mode change.</summary>
    public void RefreshMode()
    {
        _mode = ReadMode(_deviceName);
        UpdateSummary();
    }

    /// <summary>Shows the level the monitor reports (or was last set to), without sending it back.</summary>
    public void UpdateLevel()
    {
        HasLevel = Included && Reported is not null;
        if (!Included)
        {
            Stop();
            return;
        }
        ShowReported();
    }

    /// <summary>Windows HDR is on: gamma changes are paused there.</summary>
    [ObservableProperty] public partial bool IsHdr { get; set; }

    /// <summary>Windows only allowed a milder version of the profile.</summary>
    [ObservableProperty] public partial bool IsLimited { get; set; }

    [ObservableProperty] public partial bool NoVibrance { get; set; }

    [ObservableProperty] public partial bool Included { get; set; }
    [ObservableProperty] public partial string Summary { get; set; } = "";

    partial void OnIncludedChanged(bool value)
    {
        if (_syncing)
            return;
        if (!_app.Config.Monitors.TryGetValue(_key, out MonitorConfig? config))
        {
            config = new MonitorConfig { Name = Name };
            _app.Config.Monitors[_key] = config;
        }
        if (config.Excluded == !value)
            return;
        config.Excluded = !value;
        _app.SettingsChanged();
        UpdateSummary();
        Stop();
        UpdateLevel();
        UpdateBatteryRefresh();
        if (value)
            _app.RereadMonitorLevels();
    }

    [RelayCommand]
    private void AllowFullRange()
    {
        if (GammaRange.TryEnableExtended())
            _app.OnDisplayChanged();
    }

    private void UpdateBatteryRefresh() => ShowBatteryRefresh = HasBatteryRefresh && Included;

    private static string ReadMode(string deviceName) =>
        DisplayModes.Current(deviceName) is { } m
            ? string.Create(CultureInfo.CurrentCulture, $"{m.Width} × {m.Height} · {m.RefreshHz} Hz")
            : "";

    private void UpdateSummary()
    {
        string showing;
        if (!Included)
            showing = Loc.Get("Displays_LeftAlone");
        else if (_app.Config.IsOff)
            showing = Loc.Get("Displays_ShowingOff");
        else if (_app.Config.IsPaused)
            showing = Loc.Get("Displays_ShowingOriginal");
        else if (_app.Current?.Monitors.GetValueOrDefault(_key)?.ProfileId is { } id && _app.FindProfile(id) is { } profile)
            showing = Loc.Format("Displays_Showing", profile.Name);
        else
            showing = "";
        Summary = string.Join(" · ", new[] { _mode, showing }.Where(t => t.Length > 0));
    }
}
