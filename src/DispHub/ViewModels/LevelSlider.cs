// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DispHub.ViewModels;

/// <summary>
/// A slider for a screen's own brightness. It follows what the screen reports, except just after it was moved: the
/// screen still reports levels from before then, which would pull it back. Once a move has had time to arrive, it
/// shows the screen's level again, so it never stays on one that the screen didn't take.
/// </summary>
public abstract partial class LevelSlider : ObservableObject
{
    /// <summary>Long enough for a monitor that has to be told more than once.</summary>
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(2);

    private readonly DispatcherTimer _settling = new() { Interval = SettleTime };
    private bool _showing;

    protected LevelSlider() => _settling.Tick += (_, _) => Settle();

    [ObservableProperty] public partial int Level { get; set; }

    /// <summary>The level the screen last reported, null when it no longer has one.</summary>
    protected abstract int? Reported { get; }

    /// <summary>The slider was moved: sets the screen to <paramref name="level"/>.</summary>
    protected abstract void Send(int level);

    /// <summary>Shows the level the screen reports, without sending it back.</summary>
    protected void ShowReported()
    {
        if (Reported is not { } level || (_settling.IsEnabled && level != Level))
            return;
        _settling.Stop();
        _showing = true;
        try
        {
            Level = level;
        }
        finally
        {
            _showing = false;
        }
    }

    /// <summary>The last move has had its time to arrive.</summary>
    internal void Settle()
    {
        _settling.Stop();
        ShowReported();
    }

    partial void OnLevelChanged(int value)
    {
        if (_showing)
            return;
        _settling.Stop();
        _settling.Start();
        Send(value);
    }
}
