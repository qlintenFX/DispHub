// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DispHub.Core.Model;
using DispHub.Core.Rules;
using DispHub.Localization;
using DispHub.Platform.Shell;
using DispHub.Services;

namespace DispHub.ViewModels;

/// <summary>
/// Per-app profiles: while a program is in front its profile applies; switching away brings the normal one back.
/// Shows what's in front right now, and picks programs from the ones that are running.
/// </summary>
public sealed partial class AppsViewModel : PageViewModel
{
    private readonly AppController _app;
    private readonly IUpgradeService _upgrade;
    private bool _ownChange;

    public AppsViewModel(AppController app, IUpgradeService upgrade, ProPrice price)
        : base(Loc.Get("Nav_Apps"), Wpf.Ui.Controls.SymbolRegular.AppsList24)
    {
        _app = app;
        _upgrade = upgrade;
        Price = price;
        Events.On(h => _app.ConfigChanged += h, h => _app.ConfigChanged -= h, (_, _) =>
        {
            if (!_ownChange)
                Load();
        });
        Events.On(h => _app.ForegroundChanged += h, h => _app.ForegroundChanged -= h, (_, _) => RefreshForeground());
        Events.On<ChangeSource>(h => _app.StateChanged += h, h => _app.StateChanged -= h, (_, _) => RefreshForeground());
        Load();
    }

    public ObservableCollection<AppRuleItem> Rules { get; } = [];
    public ObservableCollection<ProfileChoice> ProfileChoices { get; } = [];
    public ObservableCollection<RunningAppItem> RunningApps { get; } = [];

    /// <summary>Another app rule can be added (the free tier has one).</summary>
    [ObservableProperty] public partial bool CanAddRule { get; set; }

    public ProPrice Price { get; }

    [RelayCommand]
    private Task Upgrade() => _upgrade.PurchaseAsync();

    /// <summary>Pro isn't owned (the trial included): say that the free version does one app and Pro every app.</summary>
    [ObservableProperty] public partial bool ShowProHint { get; set; }
    [ObservableProperty] public partial string ProHintTitle { get; set; } = "";
    [ObservableProperty] public partial bool HasRules { get; set; }
    [ObservableProperty] public partial bool IsPicking { get; set; }
    [ObservableProperty] public partial string PickerQuery { get; set; } = "";
    [ObservableProperty] public partial ImageSource? ForegroundIcon { get; set; }
    [ObservableProperty] public partial string ForegroundName { get; set; } = "";
    [ObservableProperty] public partial string ForegroundStatus { get; set; } = "";
    [ObservableProperty] public partial bool CanAddForeground { get; set; }

    /// <summary>The most installed apps a search adds below the running ones.</summary>
    internal const int MostInstalled = 8;

    private List<RunningProgram> _running = [];
    private IReadOnlyList<InstalledProgram> _installed = [];

    public override void OnShown() => RefreshForeground();

    partial void OnPickerQueryChanged(string value) => FilterRunning();

    [RelayCommand]
    private void OpenPicker()
    {
        if (!CanAddRule)
        {
            _upgrade.ShowUpgrade(Loc.Get("Upgrade_AppRules"));
            return;
        }
        ShowPicker(ProgramInfo.WithWindows(), ProgramInfo.Installed());
    }

    /// <summary>Opens the picker on these running programs; a search also finds installed ones that aren't running.</summary>
    internal void ShowPicker(IEnumerable<RunningProgram> running, IReadOnlyList<InstalledProgram> installed)
    {
        _running = [.. running];
        _installed = installed;
        PickerQuery = "";
        FilterRunning();
        IsPicking = true;
    }

    [RelayCommand]
    private void ClosePicker() => IsPicking = false;

    [RelayCommand]
    private void AddRunning(RunningAppItem? item)
    {
        if (item is not null)
            Add(item.Path);
    }

    [RelayCommand]
    private void AddForeground()
    {
        if (!CanAddRule)
        {
            _upgrade.ShowUpgrade(Loc.Get("Upgrade_AppRules"));
            return;
        }
        if (_app.LastAppInFront is { } path)
            Add(path);
    }

    [RelayCommand]
    private void Browse()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.Get("Apps_ChooseProgram"),
            Filter = Loc.Get("Apps_ProgramsFilter"),
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        };
        if (dialog.ShowDialog() == true)
            Add(dialog.FileName);
    }

    internal void Save(bool reload = false)
    {
        _ownChange = !reload;
        try
        {
            _app.SettingsChanged();
        }
        finally
        {
            _ownChange = false;
        }
        RefreshForeground();
    }

    internal void Remove(AppRule rule)
    {
        _app.Config.AppRules.Remove(rule);
        Save(reload: true);
    }

    private void Add(string path)
    {
        string executable = Path.GetFileName(path);
        if (_app.Config.AppRules.Exists(r => RuleEngine.Matches(r, path)))
        {
            IsPicking = false;
            return;
        }
        Profile profile = _app.Config.Profiles.FirstOrDefault(p => p.Id != _app.Config.ActiveProfileId) ?? _app.Config.Profiles[0];
        _app.Config.AppRules.Add(new AppRule { Executable = executable, Path = path, ProfileId = profile.Id });
        IsPicking = false;
        Save(reload: true);
    }

    private void FilterRunning()
    {
        RunningApps.Clear();
        string query = PickerQuery.Trim();
        foreach (RunningProgram program in _running.Where(p => query.Length == 0 ||
                     p.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                     p.WindowTitle.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                     Path.GetFileName(p.Path).Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            Show(program.Path, program.Name, program.WindowTitle);
        }
        if (query.Length == 0)
            return;
        // A game that isn't running yet can be found by name too.
        foreach (InstalledProgram program in _installed
                     .Where(p => !_running.Exists(r => string.Equals(r.Path, p.Path, StringComparison.OrdinalIgnoreCase)) &&
                                 (p.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                                  Path.GetFileName(p.Path).Contains(query, StringComparison.OrdinalIgnoreCase)))
                     .Take(MostInstalled))
        {
            Show(program.Path, program.Name, Loc.Get("Apps_NotRunning"));
        }

        void Show(string path, string name, string detail)
        {
            bool hasRule = _app.Config.AppRules.Exists(r => RuleEngine.Matches(r, path));
            RunningApps.Add(new RunningAppItem(path, name, detail, AppIcons.For(path), hasRule));
        }
    }

    private void Load()
    {
        CanAddRule = _app.Features.CanAddAppRule(_app.Config.AppRules.Count);
        ShowProHint = !_app.Features.IsPro;
        ProHintTitle = _app.Features.InTrial ? Loc.Get("Trial_CardTitle") : "DispHub Pro";
        ProfileChoices.Clear();
        foreach (Profile profile in _app.Config.Profiles)
            ProfileChoices.Add(ProfileChoice.From(profile));
        Rules.Clear();
        for (int i = 0; i < _app.Config.AppRules.Count; i++)
            Rules.Add(new AppRuleItem(this, _app.Config.AppRules[i], ProfileChoices, isLocked: !_app.Features.CanUseAppRule(i)));
        HasRules = Rules.Count > 0;
        RefreshForeground();
    }

    private void RefreshForeground()
    {
        // The rule working now follows whatever is in front; the card shows the last real app, which may be behind
        // the taskbar the user just clicked.
        string? front = _app.ForegroundExecutable;
        int active = front is null ? -1 : _app.Config.AppRules.FindIndex(r => r.Enabled && RuleEngine.Matches(r, front));
        bool activeWorks = _app.Features.CanUseAppRule(active);
        foreach (AppRuleItem item in Rules)
            item.IsActiveNow = active >= 0 && activeWorks && item.Is(_app.Config.AppRules[active]);

        string? path = _app.LastAppInFront;
        int index = path is null ? -1 : _app.Config.AppRules.FindIndex(r => r.Enabled && RuleEngine.Matches(r, path));
        AppRule? match = index < 0 ? null : _app.Config.AppRules[index];
        bool works = _app.Features.CanUseAppRule(index);
        if (path is null)
        {
            ForegroundIcon = null;
            ForegroundName = Loc.Get("Apps_NothingYet");
            ForegroundStatus = "";
            CanAddForeground = false;
            return;
        }
        ForegroundIcon = AppIcons.For(path);
        ForegroundName = ProgramInfo.DisplayName(path);
        Profile? profile = match is null ? null : RuleEngine.FindProfile(_app.Config, match.ProfileId);
        ForegroundStatus = profile is not null
            ? Loc.Format(works ? "Apps_ForegroundRule" : "Apps_ForegroundRulePro", profile.Name)
            : Loc.Get("Apps_ForegroundNoRule");
        CanAddForeground = match is null && !_app.Config.AppRules.Exists(r => RuleEngine.Matches(r, path));
    }
}

public sealed record RunningAppItem(string Path, string Name, string WindowTitle, ImageSource? Icon, bool HasRule)
{
    public string FileName => System.IO.Path.GetFileName(Path);
}

public sealed partial class AppRuleItem : ObservableObject
{
    private readonly AppsViewModel _owner;
    private readonly AppRule _rule;
    private readonly bool _ready;

    public AppRuleItem(AppsViewModel owner, AppRule rule, IReadOnlyList<ProfileChoice> profiles, bool isLocked = false)
    {
        _owner = owner;
        _rule = rule;
        IsLocked = isLocked;
        Profiles = profiles;
        string? path = rule.Path ?? (Path.IsPathRooted(rule.Executable) ? rule.Executable : null);
        // A rule that only knows the name, or a folder the program has moved from: find it for its name and icon.
        if (path is null || !File.Exists(path))
            path = ProgramInfo.Find(rule.Executable) ?? path;
        Icon = AppIcons.For(path ?? rule.Executable);
        Name = path is not null ? ProgramInfo.DisplayName(path) : Path.GetFileNameWithoutExtension(rule.Executable);
        Executable = Path.GetFileName(rule.Executable);
        Enabled = rule.Enabled;
        Profile = profiles.FirstOrDefault(p => p.Id == rule.ProfileId);
        _ready = true;
    }

    public IReadOnlyList<ProfileChoice> Profiles { get; }
    public ImageSource? Icon { get; }

    /// <summary>Past the free tier's one rule: kept, but it waits for Pro.</summary>
    public bool IsLocked { get; }
    public string Name { get; }
    public string Executable { get; }

    [ObservableProperty] public partial bool Enabled { get; set; }
    [ObservableProperty] public partial ProfileChoice? Profile { get; set; }
    [ObservableProperty] public partial bool IsActiveNow { get; set; }

    internal bool Is(AppRule rule) => ReferenceEquals(rule, _rule);

    partial void OnEnabledChanged(bool value)
    {
        if (!_ready || value == _rule.Enabled)
            return;
        _rule.Enabled = value;
        _owner.Save();
    }

    partial void OnProfileChanged(ProfileChoice? value)
    {
        if (!_ready || value is null || value.Id == _rule.ProfileId)
            return;
        _rule.ProfileId = value.Id;
        _owner.Save();
    }

    [RelayCommand]
    private void Remove() => _owner.Remove(_rule);
}
