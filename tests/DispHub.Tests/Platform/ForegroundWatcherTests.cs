// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Platform.Shell;
using Windows.Win32;

namespace DispHub.Tests.Platform;

public sealed class ForegroundWatcherTests
{
    private const nint App = 0x50848;
    private const nint Switcher = 0x2407EC;

    [Fact]
    public void LateAltTabSwitcherEvent_KeepsTheWindowInFront()
    {
        // Windows 11 reports its Alt+Tab switcher in front a few milliseconds after the chosen window came to the front.
        Assert.Equal(App, ForegroundWatcher.WindowToCheck(PInvoke.EVENT_SYSTEM_FOREGROUND, Switcher, App, eventWindowWasInFront: false));
    }

    [Fact]
    public void Restore_LooksAtTheWindowInFront()
    {
        Assert.Equal(App, ForegroundWatcher.WindowToCheck(PInvoke.EVENT_SYSTEM_MINIMIZEEND, App, App, eventWindowWasInFront: true));
        Assert.Equal(0, ForegroundWatcher.WindowToCheck(PInvoke.EVENT_SYSTEM_MINIMIZEEND, App, 0, eventWindowWasInFront: true));
    }

    [Fact]
    public void MinimisingTheWindowInFront_WithNothingInFront_LooksAtThatWindow()
    {
        Assert.Equal(App, ForegroundWatcher.WindowToCheck(PInvoke.EVENT_SYSTEM_MINIMIZESTART, App, 0, eventWindowWasInFront: true));
        Assert.Equal(0, ForegroundWatcher.WindowToCheck(PInvoke.EVENT_SYSTEM_MINIMIZESTART, App, 0, eventWindowWasInFront: false));
    }
}
