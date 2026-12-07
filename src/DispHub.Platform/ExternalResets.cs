// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

namespace DispHub.Platform;

/// <summary>
/// Another program putting its own colours back. DispHub puts the profile back each time, but more than
/// <see cref="MaxPerMinute"/> times in a minute is a fight that would only flicker, so it stops for <see cref="Pause"/>,
/// or until the next profile.
/// </summary>
internal sealed class ExternalResets
{
    public const int MaxPerMinute = 3;
    public static readonly TimeSpan Pause = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Queue<DateTimeOffset> _times = new();
    private DateTimeOffset _pausedUntil;

    /// <summary>DispHub has stopped putting the profile back for now.</summary>
    public bool IsPaused(DateTimeOffset now) => now < _pausedUntil;

    /// <summary>Counts a reset at <paramref name="now"/>; true when it starts the pause rather than being put back.</summary>
    public bool Count(DateTimeOffset now)
    {
        while (_times.Count > 0 && now - _times.Peek() > Window)
            _times.Dequeue();
        _times.Enqueue(now);
        if (_times.Count <= MaxPerMinute)
            return false;
        _pausedUntil = now + Pause;
        _times.Clear();
        return true;
    }

    /// <summary>A new profile or setting: put it back again, even if the other program won before.</summary>
    public void Clear()
    {
        _pausedUntil = default;
        _times.Clear();
    }
}
