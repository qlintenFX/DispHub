// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DispHub.Core.Color;
using DispHub.Core.Model;
using DispHub.Core.Rules;
using DispHub.Localization;
using DispHub.Platform.Displays;
using DispHub.Services;

namespace DispHub.ViewModels;

/// <summary>
/// The panel that opens from the notification area: switch profile, pause, and nudge brightness and warmth of what's
/// on screen, without opening the main window.
/// </summary>
public sealed partial class QuickPanelViewModel : ObservableObject
{
    private readonly AppController _app;
    private bool _loading;
    private Guid? _adjusting;

    public QuickPanelViewModel(AppController app)
    {
        _app = app;
        _app.StateChanged += (_, _) => RefreshIfOpen();
        _app.ConfigChanged += (_, _) => RefreshIfOpen();
        _app.ProfileEdited += (_, id) => OnProfileEdited(id);
        _app.PowerChanged += (_, _) => RefreshIfOpen();
        _app.MonitorLevelsChanged += (_, _) =>
        {
            if (IsOpen)
                RefreshScreens();
        };
        _app.MonitorWriteFinished += (_, key) =>
        {
            if (IsOpen && Screens.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase)) is { } screen)
                screen.OnWriteFinished();
        };
    }

    /// <summary>
    /// The panel is on screen. Only then does it follow changes (it catches up as it opens): a hidden panel
    /// redrawing its previews at every hotkey would keep their memory in use while DispHub sits in the tray.
    /// </summary>
    public bool IsOpen { get; set; }

    /// <summary>Opens the main window; set by the tray.</summary>
    public Action? OpenWindow { get; set; }

    /// <summary>Asks the panel to close.</summary>
    public event EventHandler? CloseRequested;

    public ObservableCollection<QuickProfile> Profiles { get; } = [];

    /// <summary>Screens whose own brightness DispHub can set: a laptop's panel, or a monitor over DDC/CI.</summary>
    public ObservableCollection<QuickScreen> Screens { get; } = [];

    [ObservableProperty] public partial bool HasScreens { get; set; }

    /// <summary>Profiles on (the switch at the top).</summary>
    [ObservableProperty] public partial bool IsActive { get; set; }

    /// <summary>DispHub's master switch (the power button).</summary>
    [ObservableProperty] public partial bool IsOn { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial bool CanAdjust { get; set; }
    [ObservableProperty] public partial string AdjustingText { get; set; } = "";
    [ObservableProperty] public partial double Brightness { get; set; }
    [ObservableProperty] public partial double Warmth { get; set; }

    /// <summary>How far the warmth slider goes: from neutral down to this colour temperature.</summary>
    public const double WarmestK = 2700;

    /// <summary>The warmth slider's range, from neutral (0) to <see cref="WarmestK"/>.</summary>
    public const double WarmthRange = ColorSettings.NeutralTemperatureK - WarmestK;

    /// <summary>
    /// The warmth slider's position, from 0 (neutral) to <see cref="WarmthRange"/> (warmest). The slider runs left to
    /// right and fills as the colour gets warmer; a reversed slider would fill from the right-hand end.
    /// </summary>
    public double WarmthLevel
    {
        get => ColorSettings.NeutralTemperatureK - Warmth;
        set => Warmth = ColorSettings.NeutralTemperatureK - value;
    }

    private void RefreshIfOpen()
    {
        if (IsOpen)
            Refresh();
    }

    private void OnProfileEdited(Guid id)
    {
        if (!IsOpen)
            return;
        if (_app.FindProfile(id) is { } profile)
        {
            if (Profiles.FirstOrDefault(p => p.Id == id) is { } tile)
                tile.UpdateColor(profile.Color);
            if (_adjusting == id)
            {
                _loading = true;
                try
                {
                    Brightness = profile.Color.Brightness;
                    Warmth = profile.Color.TemperatureK;
                }
                finally
                {
                    _loading = false;
                }
            }
        }
        RefreshScreens();
    }

    /// <summary>The panel has just come on screen.</summary>
    public void Shown()
    {
        IsOpen = true;
        Refresh();
        // A monitor's own buttons may have changed its brightness; the sliders follow once it has been read.
        _app.RereadMonitorLevels();
    }

    public void Refresh()
    {
        _loading = true;
        try
        {
            AppConfig config = _app.Config;
            RuleOutput? current = _app.Current;
            IsActive = _app.ProfilesOn;
            IsOn = !config.IsOff;

            Profiles.Clear();
            foreach (Profile profile in config.Profiles.Take(Math.Min(8, _app.Features.MaxProfiles)))
                Profiles.Add(new QuickProfile(this, profile.Id, profile.Name, profile.Color, !config.IsPaused && !config.IsOff && current?.ProfileId == profile.Id));

            Profile? active = current?.ProfileId is { } id ? _app.FindProfile(id) : null;
            Status = config.IsOff ? Loc.Get("Quick_Off")
                : config.IsPaused || active is null ? Loc.Get("Quick_Paused")
                : Loc.Format(current!.Reason switch
                {
                    TargetReason.Schedule => "Quick_FromSchedule",
                    TargetReason.AppRule => "Quick_FromApp",
                    _ => "Quick_Active",
                }, active.Name);

            _adjusting = config.IsPaused || config.IsOff ? null : active?.Id;
            CanAdjust = _adjusting is not null;
            // Always a line here, so the sliders don't move when there's nothing to adjust.
            AdjustingText = _adjusting is null ? Loc.Get("Quick_NothingToAdjust") : Loc.Format("Quick_Adjusting", active!.Name);
            Brightness = active?.Color.Brightness ?? 0;
            Warmth = active?.Color.TemperatureK ?? ColorSettings.NeutralTemperatureK;
        }
        finally
        {
            _loading = false;
        }
        RefreshScreens();
    }

    private void RefreshScreens()
    {
        IReadOnlyDictionary<string, int> levels = _app.MonitorLevels;
        List<MonitorInfo> screens =
        [
            .. _app.Monitors
                .Select(m => m.Monitor)
                .Where(m => levels.ContainsKey(m.Key) && !_app.IsMonitorExcluded(m.Key)),
        ];
        if (screens.Select(m => m.Key).SequenceEqual(Screens.Select(s => s.Key), StringComparer.OrdinalIgnoreCase))
        {
            // Same screens: move the sliders without rebuilding them, which would drop one being dragged.
            foreach (QuickScreen screen in Screens)
                screen.Show();
            HasScreens = Screens.Count > 0;
            return;
        }
        foreach (QuickScreen screen in Screens)
            screen.Stop();
        Screens.Clear();
        foreach (MonitorInfo monitor in screens)
            Screens.Add(new QuickScreen(_app, monitor.Key, screens.Count == 1 ? Loc.Get("Quick_Screen") : monitor.Name));
        HasScreens = Screens.Count > 0;
    }

    partial void OnIsActiveChanged(bool value)
    {
        if (!_loading && value != _app.ProfilesOn)
            _app.SetProfilesOn(value, ChangeSource.Tray);
    }

    partial void OnBrightnessChanged(double value) => Adjust(c => c with { Brightness = (int)Math.Round(value) });

    partial void OnWarmthChanged(double value)
    {
        OnPropertyChanged(nameof(WarmthLevel));
        Adjust(c => c with { TemperatureK = (int)(Math.Round(value / 100) * 100) });
    }

    internal void Activate(Guid profileId) => _app.ActivateProfile(profileId, ChangeSource.Tray);

    [RelayCommand]
    private void Open()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
        OpenWindow?.Invoke();
    }

    [RelayCommand]
    private void TogglePower() => _app.ToggleOff(ChangeSource.Tray);

    private void Adjust(Func<ColorSettings, ColorSettings> change)
    {
        if (_loading || _adjusting is not { } id || _app.FindProfile(id) is not { } profile)
            return;
        _app.UpdateProfileColor(id, change(profile.Color).Clamp());
    }
}

/// <summary>A screen's own brightness: the backlight that its buttons, or the laptop's keys, change.</summary>
public sealed class QuickScreen : LevelSlider
{
    private readonly AppController _app;

    public QuickScreen(AppController app, string key, string name)
    {
        _app = app;
        Key = key;
        Name = name;
        Show();
    }

    public string Key { get; }
    public string Name { get; }

    protected override int? Reported => _app.MonitorLevels.TryGetValue(Key, out int level) ? level : null;

    protected override void Send(int level) => _app.SetScreenLevel(Key, level);

    internal void Show() => ShowReported();

    // What screen readers say for the screen's row.
    public override string ToString() => Name;
}

public sealed partial class QuickProfile(QuickPanelViewModel owner, Guid id, string name, ColorSettings color, bool isActive) : ObservableObject
{
    private ColorSettings _color = color;

    public Guid Id { get; } = id;
    public string Name { get; } = name;
    [ObservableProperty] public partial System.Windows.Media.ImageSource Preview { get; set; } = Controls.ColorPreview.Render(color);
    public bool IsActive { get; } = isActive;

    internal void UpdateColor(ColorSettings color)
    {
        if (color == _color)
            return;
        _color = color;
        Preview = Controls.ColorPreview.Render(color);
    }

    // What screen readers say for the profile's tile.
    public override string ToString() => Name;

    [RelayCommand]
    private void Activate() => owner.Activate(Id);
}
