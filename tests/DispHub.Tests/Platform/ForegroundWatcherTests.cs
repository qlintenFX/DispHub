// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Platform.Shell;
using Microsoft.Extensions.Time.Testing;

namespace DispHub.Tests.Platform;

public sealed class ForegroundWatcherTests
{
    private const uint OwnPid = 9999;
    private const nint HwndNight = 0x1001;
    private const nint HwndOther = 0x1002;
    private const nint HwndExplorer = 0x1003;
    private const nint HwndDispHub = 0x1004;
    private const nint HwndUwpSettings = 0x2001;
    private const nint HwndUwpPhotos = 0x2002;

    private readonly FakeWindowSystem _win = new();
    private readonly FakeTimeProvider _clock = new();
    private readonly Queue<Action> _posted = new();

    private ForegroundWatcher CreateWatcher(bool autoDispatch = true)
    {
        Action<Action> dispatch = autoDispatch ? action => action() : action => _posted.Enqueue(action);
        return new ForegroundWatcher(_win, _clock, OwnPid, dispatch, useNativeHooks: false);
    }

    [Fact]
    public void ForegroundEvent_SwitchesBetweenVisibleApps_AndIgnoresOwnProcess()
    {
        _win.Foreground = HwndOther;
        using ForegroundWatcher watcher = CreateWatcher();
        watcher.Start();
        Assert.Equal(@"C:\Apps\OtherApp.exe", watcher.Current);

        int changes = 0;
        watcher.Changed += (_, _) => changes++;

        _win.Foreground = HwndNight;
        watcher.HandleEvent(ForegroundWatcher.EventSystemForeground, HwndNight);
        Assert.Equal(@"C:\Apps\NightApp.exe", watcher.Current);
        Assert.Equal(1, changes);

        // DispHub's own window leaves the app behind it active.
        _win.Foreground = HwndDispHub;
        watcher.HandleEvent(ForegroundWatcher.EventSystemForeground, HwndDispHub);
        Assert.Equal(@"C:\Apps\NightApp.exe", watcher.Current);
        Assert.Equal(1, changes);

        _win.Foreground = HwndOther;
        watcher.HandleEvent(ForegroundWatcher.EventSystemForeground, HwndOther);
        Assert.Equal(@"C:\Apps\OtherApp.exe", watcher.Current);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void MinimizeStart_DropsAppImmediately_WhenWindowStaysForegroundIconic()
    {
        _win.Foreground = HwndNight;
        using ForegroundWatcher watcher = CreateWatcher();
        watcher.Start();
        Assert.Equal(@"C:\Apps\NightApp.exe", watcher.Current);

        int changes = 0;
        watcher.Changed += (_, _) => changes++;

        // Windows leaves the minimised window as GetForegroundWindow when nothing else takes focus.
        _win.Inactive.Add(HwndNight);
        watcher.HandleEvent(ForegroundWatcher.EventSystemMinimizeStart, HwndNight);

        Assert.Null(watcher.Current);
        Assert.Equal(1, changes);

        // Stays cleared after settle and backup ticks.
        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(watcher.Current);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void MinimizeStart_DropsAppImmediately_WhenForegroundBecomesNull()
    {
        _win.Foreground = HwndNight;
        using ForegroundWatcher watcher = CreateWatcher();
        watcher.Start();

        _win.Foreground = 0;
        watcher.HandleEvent(ForegroundWatcher.EventSystemMinimizeStart, HwndNight);

        Assert.Null(watcher.Current);
    }

    [Fact]
    public void MinimizeStart_DropsAppBeforeDelayedHandoff_AndPicksUpNextWindow()
    {
        _win.Foreground = HwndNight;
        using ForegroundWatcher watcher = CreateWatcher();
        watcher.Start();

        // Minimise begins; IsIconic hasn't even flipped yet and the window behind it takes foreground 30 ms later
        // without firing EVENT_SYSTEM_FOREGROUND.
        watcher.HandleEvent(ForegroundWatcher.EventSystemMinimizeStart, HwndNight);
        Assert.Null(watcher.Current);

        // Still on HwndNight at +10 ms: suppressed while minimising, doesn't falsely snap back.
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        Assert.Null(watcher.Current);

        // At +20 ms the window behind it takes foreground.
        _win.Inactive.Add(HwndNight);
        _win.Foreground = HwndOther;
        _clock.Advance(TimeSpan.FromMilliseconds(25));
        Assert.Equal(@"C:\Apps\OtherApp.exe", watcher.Current);
    }

    [Fact]
    public void MinimizeStart_DropsTrackedApp_EvenWhenDispHubIsInFront()
    {
        _win.Foreground = HwndNight;
        using ForegroundWatcher watcher = CreateWatcher();
        watcher.Start();

        // User brings DispHub up (Night stays active), then minimises Night.
        _win.Foreground = HwndDispHub;
        watcher.HandleEvent(ForegroundWatcher.EventSystemForeground, HwndDispHub);
        Assert.Equal(@"C:\Apps\NightApp.exe", watcher.Current);

        _win.Inactive.Add(HwndNight);
        watcher.HandleEvent(ForegroundWatcher.EventSystemMinimizeStart, HwndNight);
        Assert.Null(watcher.Current);
    }

    [Fact]
    public void MinimizeStart_OfBackgroundWindow_LeavesActiveAppAlone()
    {
        _win.Foreground = HwndNight;
        using ForegroundWatcher watcher = CreateWatcher();
        watcher.Start();
        int changes = 0;
        watcher.Changed += (_, _) => changes++;

        _win.Inactive.Add(HwndOther);
        watcher.HandleEvent(ForegroundWatcher.EventSystemMinimizeStart, HwndOther);

        Assert.Equal(@"C:\Apps\NightApp.exe", watcher.Current);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void MinimizeEnd_TaskbarRestoreRace_CatchesHandoffWithinTensOfMilliseconds()
    {
        _win.Foreground = HwndExplorer;
        _win.Inactive.Add(HwndNight);
        using ForegroundWatcher watcher = CreateWatcher();
        watcher.Start();
        Assert.Equal(@"C:\Windows\explorer.exe", watcher.Current);

        // Taskbar restore: MINIMIZEEND fires while GetForegroundWindow is still Shell_TrayWnd (explorer.exe).
        _win.Inactive.Remove(HwndNight);
        watcher.HandleEvent(ForegroundWatcher.EventSystemMinimizeEnd, HwndNight);
        Assert.Equal(@"C:\Windows\explorer.exe", watcher.Current);

        // 15 ms later Windows moves foreground to HwndNight without firing EVENT_SYSTEM_FOREGROUND.
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        _win.Foreground = HwndNight;
        _clock.Advance(TimeSpan.FromMilliseconds(10));

        // Caught in 20 ms via settle check instead of waiting 1000 ms for the backup timer.
        Assert.Equal(@"C:\Apps\NightApp.exe", watcher.Current);
    }

    [Fact]
    public void MinimizeEnd_BackgroundRestore_DoesNotStealProfile()
    {
        _win.Foreground = HwndOther;
        _win.Inactive.Add(HwndNight);
        using ForegroundWatcher watcher = CreateWatcher();
        watcher.Start();

        // HwndNight is restored in the background without taking foreground.
        _win.Inactive.Remove(HwndNight);
        watcher.HandleEvent(ForegroundWatcher.EventSystemMinimizeEnd, HwndNight);
        _clock.Advance(TimeSpan.FromMilliseconds(300));

        Assert.Equal(@"C:\Apps\OtherApp.exe", watcher.Current);
    }

    [Fact]
    public void SwitchEnd_AltTabRace_CatchesLateForegroundHandoff()
    {
        _win.Foreground = HwndExplorer;
        using ForegroundWatcher watcher = CreateWatcher();
        watcher.Start();

        // Alt+Tab closes (SWITCHEND), foreground flips to HwndNight 15 ms later without EVENT_SYSTEM_FOREGROUND.
        watcher.HandleEvent(ForegroundWatcher.EventSystemSwitchEnd, 0);
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        _win.Foreground = HwndNight;
        _clock.Advance(TimeSpan.FromMilliseconds(10));

        Assert.Equal(@"C:\Apps\NightApp.exe", watcher.Current);
    }

    [Fact]
    public void ForegroundEvent_WhileStillIconic_WaitsUntilWindowUnminimises()
    {
        _win.Foreground = HwndOther;
        _win.Inactive.Add(HwndNight);
        using ForegroundWatcher watcher = CreateWatcher();
        watcher.Start();

        // Windows fires FOREGROUND just before clearing WS_MINIMIZE on restore.
        _win.Foreground = HwndNight;
        watcher.HandleEvent(ForegroundWatcher.EventSystemForeground, HwndNight);
        Assert.Null(watcher.Current);

        // 12 ms later WS_MINIMIZE clears.
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        _win.Inactive.Remove(HwndNight);
        _clock.Advance(TimeSpan.FromMilliseconds(10));

        Assert.Equal(@"C:\Apps\NightApp.exe", watcher.Current);
    }

    [Fact]
    public void ApplicationFrameHost_UnwrapsHostedUwpApp_AndSwitchesBetweenUwpApps()
    {
        _win.Foreground = HwndUwpSettings;
        using ForegroundWatcher watcher = CreateWatcher();
        watcher.Start();
        Assert.Equal(@"C:\Windows\ImmersiveControlPanel\SystemSettings.exe", watcher.Current);

        // Both UWP windows share ApplicationFrameHost.exe's PID; switching between them must still fire.
        _win.Foreground = HwndUwpPhotos;
        watcher.HandleEvent(ForegroundWatcher.EventSystemForeground, HwndUwpPhotos);
        Assert.Equal(@"C:\WindowsApps\Photos.exe", watcher.Current);

        // Late-attaching hosted CoreWindow on a freshly opened UWP frame is picked up during settle.
        _win.HostedPids[HwndUwpSettings] = 0;
        _win.Foreground = HwndUwpSettings;
        watcher.HandleEvent(ForegroundWatcher.EventSystemForeground, HwndUwpSettings);
        Assert.Null(watcher.Current);

        _win.HostedPids[HwndUwpSettings] = 201;
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        Assert.Equal(@"C:\Windows\ImmersiveControlPanel\SystemSettings.exe", watcher.Current);
    }

    [Fact]
    public void CheckInBackground_ReadsFreshForegroundOnUiThread_NotStaleCapture()
    {
        _win.Foreground = HwndOther;
        using ForegroundWatcher watcher = CreateWatcher(autoDispatch: false);
        watcher.Start();
        Assert.Equal(@"C:\Apps\OtherApp.exe", watcher.Current);

        // Background check runs while Night is briefly foreground and queues a UI refresh.
        _win.Foreground = HwndNight;
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Single(_posted);

        // Before the posted refresh executes on the UI thread, the user switches back to Other.
        _win.Foreground = HwndOther;
        watcher.HandleEvent(ForegroundWatcher.EventSystemForeground, HwndOther);
        Assert.Equal(@"C:\Apps\OtherApp.exe", watcher.Current);

        // Running the queued refresh must see the current foreground (Other), not stale Night.
        _posted.Dequeue()();
        Assert.Equal(@"C:\Apps\OtherApp.exe", watcher.Current);
    }

    [Fact]
    public void CheckInBackground_ClearsMinimisedOrNullForeground_IfEventWasMissed()
    {
        _win.Foreground = HwndNight;
        using ForegroundWatcher watcher = CreateWatcher();
        watcher.Start();
        Assert.Equal(@"C:\Apps\NightApp.exe", watcher.Current);

        // Minimised without an event reaching us.
        _win.Inactive.Add(HwndNight);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(watcher.Current);

        // Restored via event, then foreground becomes null without an event.
        _win.Inactive.Remove(HwndNight);
        watcher.HandleEvent(ForegroundWatcher.EventSystemForeground, HwndNight);
        Assert.Equal(@"C:\Apps\NightApp.exe", watcher.Current);

        _win.Foreground = 0;
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(watcher.Current);
    }

    [Fact]
    public void RapidMinimizeRestoreCycles_StayConsistent()
    {
        _win.Foreground = HwndNight;
        using ForegroundWatcher watcher = CreateWatcher();
        watcher.Start();

        for (int i = 0; i < 10; i++)
        {
            _win.Inactive.Add(HwndNight);
            watcher.HandleEvent(ForegroundWatcher.EventSystemMinimizeStart, HwndNight);
            Assert.Null(watcher.Current);

            _win.Foreground = HwndExplorer;
            watcher.HandleEvent(ForegroundWatcher.EventSystemForeground, HwndExplorer);
            Assert.Equal(@"C:\Windows\explorer.exe", watcher.Current);

            _win.Inactive.Remove(HwndNight);
            watcher.HandleEvent(ForegroundWatcher.EventSystemMinimizeEnd, HwndNight);
            _clock.Advance(TimeSpan.FromMilliseconds(10));
            _win.Foreground = HwndNight;
            _clock.Advance(TimeSpan.FromMilliseconds(10));
            Assert.Equal(@"C:\Apps\NightApp.exe", watcher.Current);
        }
    }

    [Fact]
    public void Dispose_IgnoresLaterEventsAndTimers()
    {
        _win.Foreground = HwndOther;
        ForegroundWatcher watcher = CreateWatcher();
        watcher.Start();
        int changes = 0;
        watcher.Changed += (_, _) => changes++;

        watcher.Dispose();
        _win.Foreground = HwndNight;
        watcher.HandleEvent(ForegroundWatcher.EventSystemForeground, HwndNight);
        _clock.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(0, changes);
        Assert.Equal(@"C:\Apps\OtherApp.exe", watcher.Current);
    }

    private sealed class FakeWindowSystem : IWindowSystem
    {
        public nint Foreground { get; set; }
        public HashSet<nint> Inactive { get; } = [];
        public Dictionary<nint, uint> HostedPids { get; } = new()
        {
            [HwndUwpSettings] = 201,
            [HwndUwpPhotos] = 202,
        };

        public nint GetForegroundWindow() => Foreground;

        public nint GetRootWindow(nint window) => window;

        public uint GetProcessId(nint window) => window switch
        {
            HwndNight => 101,
            HwndOther => 102,
            HwndExplorer => 103,
            HwndDispHub => OwnPid,
            HwndUwpSettings or HwndUwpPhotos => 200,
            _ => 0,
        };

        public bool IsInactive(nint window) => window == 0 || Inactive.Contains(window);

        public string? GetProgram(uint processId) => processId switch
        {
            101 => @"C:\Apps\NightApp.exe",
            102 => @"C:\Apps\OtherApp.exe",
            103 => @"C:\Windows\explorer.exe",
            OwnPid => @"C:\Apps\DispHub.exe",
            200 => @"C:\Windows\System32\ApplicationFrameHost.exe",
            201 => @"C:\Windows\ImmersiveControlPanel\SystemSettings.exe",
            202 => @"C:\WindowsApps\Photos.exe",
            _ => null,
        };

        public uint GetHostedProcessId(nint window, uint hostProcessId) => HostedPids.GetValueOrDefault(window);
    }
}
