// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DispHub.ViewModels;

/// <summary>
/// A slider for a screen's own brightness. It follows what the screen reports, except just after it was moved: the
/// screen still reports levels from before then, which would pull it back. Once the write finishes (or a fallback
/// timeout elapses), it shows the screen's level again, so it never stays on one that the screen didn't take.
/// </summary>
public abstract partial class LevelSlider : ObservableObject
{
    /// <summary>Fallback ceiling longer than worst-case DDC/CI unwedge + retry so recovery doesn't snap mid-write.</summary>
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(5);

    /// <summary>Quiet window after the last user tick so a finishing write never fights an active drag.</summary>
    private const long MinSettleAfterMoveMs = 150;

    private readonly DispatcherTimer _settling = new() { Interval = SettleTime };
    private bool _showing;
    private long _lastUserMoveAt;

    protected LevelSlider() => _settling.Tick += (_, _) => Settle();

    [ObservableProperty] public partial int Level { get; set; }

    /// <summary>The level the screen last reported, null when it no longer has one.</summary>
    protected abstract int? Reported { get; }

    /// <summary>False while the slider's display is excluded so edits aren't sent or treated as pending writes.</summary>
    protected virtual bool CanSend => true;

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

    /// <summary>Called when the brightness thread finished writing to this screen with no newer level waiting.</summary>
    internal void OnWriteFinished()
    {
        if (!_settling.IsEnabled || Environment.TickCount64 - _lastUserMoveAt < MinSettleAfterMoveMs)
            return;
        Settle();
    }

    /// <summary>The last move has had its time to arrive.</summary>
    internal void Settle()
    {
        _settling.Stop();
        ShowReported();
    }

    /// <summary>Stops the settle timer when the slider's row is removed or the page closes.</summary>
    internal void Stop() => _settling.Stop();

    partial void OnLevelChanged(int value)
    {
        if (_showing || !CanSend)
            return;
        _lastUserMoveAt = Environment.TickCount64;
        _settling.Stop();
        _settling.Start();
        Send(value);
    }
}
