// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

namespace DispHub.Platform.Displays;

/// <summary>One monitor's DDC/CI line, a message at a time. Exists so the conversation can be tested.</summary>
internal interface IDdcChannel
{
    /// <summary>
    /// Asks for the brightness; null when no usable answer came. <paramref name="never"/> says that asking again won't
    /// help, because there is no DDC/CI here or the monitor has no such setting.
    /// </summary>
    HardwareLevel? Read(out bool never);

    /// <summary>Sends a brightness. True only says that it was sent: monitors can take a change and ignore it.</summary>
    bool Write(int value);

    void Pause(int milliseconds);
}

/// <summary>
/// How to talk to monitors that are bad at DDC/CI. Measured on an MSI G27CQ4: it refuses a change sent less than about
/// 30 ms after a read, and every few reads its line gets stuck. Reads then fail, and it says yes to changes without
/// making them, until it is asked again and again without a pause.
/// </summary>
internal static class DdcConversation
{
    /// <summary>The rest a monitor needs between a read and a change, either way round.</summary>
    internal const int PauseMilliseconds = 50;

    private const int MaxReads = 20;
    private const int MaxReadMilliseconds = 1500;
    private const int MaxWrites = 4;

    /// <summary>Asks until an answer comes, without a pause: that is what gets a stuck line going again.</summary>
    public static HardwareLevel? Read(IDdcChannel channel)
    {
        long start = Environment.TickCount64;
        for (int i = 0; i < MaxReads && Environment.TickCount64 - start < MaxReadMilliseconds; i++)
        {
            if (channel.Read(out bool never) is { } level)
                return level;
            if (never)
                return null;
        }
        return null;
    }

    /// <summary>
    /// Sets the brightness and reads it back, again if it didn't arrive. Not read back when
    /// <paramref name="newerWaiting"/> says that another level follows.
    /// </summary>
    public static bool Write(IDdcChannel channel, int percent, int maximum, Func<bool> newerWaiting)
    {
        int value = (int)Math.Round(Math.Clamp(percent, 0, 100) * maximum / 100.0);
        int reached = -1;
        for (int i = 0; i < MaxWrites; i++)
        {
            channel.Pause(PauseMilliseconds);
            bool sent = channel.Write(value);
            if (newerWaiting())
                return true;
            channel.Pause(PauseMilliseconds);
            if (Read(channel) is not { } level)
                return sent; // It can't be asked, so its word has to do.
            if (level.Current == value)
                return true;
            reached = level.Current;
        }
        // Some monitors only have coarse steps: the nearest one is as good as it gets.
        return Math.Abs(reached - value) <= maximum / 20;
    }
}
