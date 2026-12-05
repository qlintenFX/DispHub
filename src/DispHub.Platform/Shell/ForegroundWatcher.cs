// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace DispHub.Platform.Shell;

public interface IForegroundWatcher : IDisposable
{
    /// <summary>Full path of the foreground program's executable (or just its file name), or null if unknown.</summary>
    string? Current { get; }

    /// <summary>Raised on the UI thread when a different program comes to the foreground.</summary>
    event EventHandler? Changed;

    void Start();
}

/// <summary>OS window queries used by <see cref="ForegroundWatcher"/>; exists so its logic can be unit-tested.</summary>
internal interface IWindowSystem
{
    nint GetForegroundWindow();

    nint GetRootWindow(nint window);

    uint GetProcessId(nint window);

    /// <summary>True when the window isn't actually shown (minimised, hidden, or DWM-cloaked).</summary>
    bool IsInactive(nint window);

    string? GetProgram(uint processId);

    /// <summary>The real app's process inside an ApplicationFrameHost window, or 0 if none is hosted yet.</summary>
    uint GetHostedProcessId(nint window, uint hostProcessId);
}

/// <summary>
/// Watches which visible program is in the foreground for per-app profiles. Hooks only the rare system switch events:
/// EVENT_SYSTEM_FOREGROUND and EVENT_SYSTEM_SWITCHEND..EVENT_SYSTEM_MINIMIZEEND (Alt+Tab end, minimise start,
/// restore end), out of context — hooking frequent events causes frame-time spikes in games on recent NVIDIA drivers.
/// When a restore, Alt+Tab end, or minimise races ahead of Windows updating GetForegroundWindow, a brief bounded
/// settle check catches the handoff within tens of milliseconds; a cheap once-a-second background check remains as
/// backup for missed events (such as a game switching to full screen).
/// Must be started on a thread with a message loop (the UI thread).
/// </summary>
public sealed unsafe class ForegroundWatcher : IForegroundWatcher
{
    internal const uint EventSystemForeground = 0x0003;
    internal const uint EventSystemSwitchEnd = 0x0015;
    internal const uint EventSystemMinimizeStart = 0x0016;
    internal const uint EventSystemMinimizeEnd = 0x0017;

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Short, bounded re-checks after a restore, Alt+Tab end, or minimise where GetForegroundWindow hadn't settled
    /// yet. Stops on the first real change (or after 180 ms); never runs while idle or gaming.
    /// </summary>
    private static readonly TimeSpan[] SettleDelays =
    [
        TimeSpan.FromMilliseconds(10),
        TimeSpan.FromMilliseconds(10),
        TimeSpan.FromMilliseconds(15),
        TimeSpan.FromMilliseconds(25),
        TimeSpan.FromMilliseconds(40),
        TimeSpan.FromMilliseconds(80),
    ];

    private static ForegroundWatcher? _instance;
    private readonly IWindowSystem _windows;
    private readonly TimeProvider _time;
    private readonly uint _ownProcessId;
    private readonly Action<Action>? _dispatchOverride;
    private readonly bool _useNativeHooks;
    private readonly Lock _timerGate = new();
    private UnhookWinEventSafeHandle? _foregroundHook;
    private UnhookWinEventSafeHandle? _stateHook;
    private ITimer? _timer;
    private ITimer? _settleTimer;
    private SynchronizationContext? _ui;
    private nint _window;
    private uint _windowProcessId;
    private nint _avoidWindow;
    private nint _unresolvedFrame;
    private int _settleStep = -1;
    private int _refreshPosted;
    private int _started;
    private int _disposed;

    public ForegroundWatcher()
        : this(WindowsWindowSystem.Instance, TimeProvider.System, (uint)Environment.ProcessId, dispatch: null, useNativeHooks: true)
    {
    }

    internal ForegroundWatcher(
        IWindowSystem windows,
        TimeProvider? time = null,
        uint? ownProcessId = null,
        Action<Action>? dispatch = null,
        bool useNativeHooks = false)
    {
        _windows = windows;
        _time = time ?? TimeProvider.System;
        _ownProcessId = ownProcessId ?? (uint)Environment.ProcessId;
        _dispatchOverride = dispatch;
        _useNativeHooks = useNativeHooks;
    }

    public string? Current { get; private set; }

    public event EventHandler? Changed;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;
        _ui = SynchronizationContext.Current;
        if (_useNativeHooks)
        {
            Volatile.Write(ref _instance, this);
            _foregroundHook = Hook(PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND);
            // Adjacent constants (0x0015..0x0017): SWITCHEND, MINIMIZESTART, MINIMIZEEND — zero events during gameplay.
            _stateHook = Hook(PInvoke.EVENT_SYSTEM_SWITCHEND, PInvoke.EVENT_SYSTEM_MINIMIZEEND);
        }
        lock (_timerGate)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                _timer = _time.CreateTimer(_ => CheckInBackground(), null, CheckInterval, CheckInterval);
                _settleTimer = _time.CreateTimer(_ => OnSettleTick(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
        }
        RefreshFromCurrentForeground();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        lock (_timerGate)
        {
            _timer?.Dispose();
            _timer = null;
            _settleTimer?.Dispose();
            _settleTimer = null;
            _settleStep = -1;
        }
        _foregroundHook?.Dispose();
        _foregroundHook = null;
        _stateHook?.Dispose();
        _stateHook = null;
        if (_useNativeHooks)
            Interlocked.CompareExchange(ref _instance, null, this);
    }

    public static string? GetProcessPath(uint processId)
    {
        using var process = new SafeProcessHandle(
            PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, processId),
            ownsHandle: true);
        if (process.IsInvalid)
            return null;

        Span<char> buffer = stackalloc char[1024];
        uint length = (uint)buffer.Length;
        return PInvoke.QueryFullProcessImageName(process, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, buffer, ref length)
            ? buffer[..(int)length].ToString()
            : null;
    }

    /// <summary>The executable's path, or at least its file name when Windows won't open the process.</summary>
    internal static string? GetProgram(uint processId)
    {
        if (GetProcessPath(processId) is { } path)
            return path;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName + ".exe";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null; // It has already exited.
        }
    }

    /// <summary>Processes a WinEvent on the UI thread; exposed internally for deterministic tests.</summary>
    internal void HandleEvent(uint eventType, nint eventHwnd)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        if (eventType == EventSystemMinimizeStart)
        {
            OnMinimizeStart(eventHwnd);
            return;
        }

        // Any non-minimise event ends suppression of a previously minimising window.
        Volatile.Write(ref _avoidWindow, 0);

        if (eventType == EventSystemMinimizeEnd)
            OnMinimizeEnd(eventHwnd);
        else if (eventType == EventSystemSwitchEnd)
            OnSwitchEnd();
        else
            OnForegroundEvent();
    }

    private void OnForegroundEvent()
    {
        RefreshOutcome outcome = RefreshCore(out _, out bool unresolvedFrame);
        if (outcome == RefreshOutcome.None || unresolvedFrame)
            StartSettle();
        else
            CancelSettle();
    }

    private void OnMinimizeStart(nint eventHwnd)
    {
        nint minimizedRoot = eventHwnd == 0 ? 0 : _windows.GetRootWindow(eventHwnd);
        nint fg = ReadForegroundRoot();

        if (minimizedRoot != 0 && minimizedRoot == _window)
        {
            OnTrackedWindowMinimizing(minimizedRoot, fg);
            return;
        }

        // Another window minimised: check whether the foreground disappeared or switched anyway.
        if (fg == 0 || (minimizedRoot != 0 && fg == minimizedRoot))
        {
            SetNone();
            if (minimizedRoot != 0 && fg == minimizedRoot)
                StartSettle(avoidWindow: minimizedRoot);
            return;
        }

        uint pid = _windows.GetProcessId(fg);
        if (pid == _ownProcessId)
            return;
        if (pid == 0 || _windows.IsInactive(fg))
            SetNone();
        else if (fg != _window || pid != _windowProcessId)
            ApplyWindow(fg, pid, out _);
    }

    private void OnTrackedWindowMinimizing(nint minimizedRoot, nint fg)
    {
        if (fg == 0 || fg == minimizedRoot)
        {
            // Windows left the minimising window as foreground (or cleared it): drop its profile right away,
            // and watch briefly in case Windows activates another window behind it after the animation.
            SetNone();
            StartSettle(avoidWindow: minimizedRoot);
            return;
        }

        uint fgPid = _windows.GetProcessId(fg);
        if (fgPid == _ownProcessId)
        {
            // DispHub itself is in front, and the app behind it just minimised: drop that app's profile.
            SetNone();
            CancelSettle();
            return;
        }

        if (fgPid == 0 || _windows.IsInactive(fg))
        {
            SetNone();
            StartSettle();
            return;
        }

        ApplyWindow(fg, fgPid, out bool unresolvedFrame);
        if (unresolvedFrame)
            StartSettle();
        else
            CancelSettle();
    }

    private void OnMinimizeEnd(nint eventHwnd)
    {
        nint restoredRoot = eventHwnd == 0 ? 0 : _windows.GetRootWindow(eventHwnd);
        RefreshOutcome outcome = RefreshCore(out nint activeRoot, out bool unresolvedFrame);

        // On taskbar restores, MINIMIZEEND often arrives while GetForegroundWindow is still the taskbar.
        // Watch briefly for the handoff instead of waiting up to a second for the backup check.
        if (unresolvedFrame || (restoredRoot != 0 && outcome != RefreshOutcome.OwnWindow && activeRoot != restoredRoot))
            StartSettle();
        else
            CancelSettle();
    }

    private void OnSwitchEnd()
    {
        nint before = _window;
        RefreshOutcome outcome = RefreshCore(out nint activeRoot, out bool unresolvedFrame);
        if (unresolvedFrame || outcome == RefreshOutcome.None || (outcome == RefreshOutcome.Active && activeRoot == before))
            StartSettle();
        else
            CancelSettle();
    }

    private static UnhookWinEventSafeHandle Hook(uint eventMin, uint eventMax) =>
        PInvoke.SetWinEventHook(eventMin, eventMax, null, &OnEvent, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT | PInvoke.WINEVENT_SKIPOWNPROCESS);

    /// <summary>Runs on a pool thread: cheap calls only, and the UI thread is woken only when the foreground changed.</summary>
    private void CheckInBackground()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        if (ProbeForegroundChanged())
            PostRefresh();
    }

    private void OnSettleTick()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        if (ProbeForegroundChanged() || Volatile.Read(ref _unresolvedFrame) != 0)
            PostRefresh();
        AdvanceSettle();
    }

    private bool ProbeForegroundChanged()
    {
        nint raw = _windows.GetForegroundWindow();
        nint root = raw == 0 ? 0 : _windows.GetRootWindow(raw);
        uint pid = 0;
        if (root != 0)
        {
            pid = _windows.GetProcessId(root);
            if (pid == _ownProcessId)
                return false;
            if (pid == 0 || root == Volatile.Read(ref _avoidWindow) || _windows.IsInactive(root))
            {
                root = 0;
                pid = 0;
            }
        }
        return root != Volatile.Read(ref _window) || pid != Volatile.Read(ref _windowProcessId);
    }

    private void PostRefresh()
    {
        if (Interlocked.Exchange(ref _refreshPosted, 1) != 0)
            return;
        if (_dispatchOverride is not null)
            _dispatchOverride(OnPostedRefresh);
        else if (_ui is not null)
            _ui.Post(_ => OnPostedRefresh(), null);
        else
            OnPostedRefresh();
    }

    private void OnPostedRefresh()
    {
        Interlocked.Exchange(ref _refreshPosted, 0);
        if (Volatile.Read(ref _disposed) != 0)
            return;
        nint beforeWindow = _window;
        string? beforeCurrent = Current;
        RefreshOutcome outcome = RefreshCore(out nint activeRoot, out bool unresolvedFrame);
        if (!unresolvedFrame && (activeRoot != beforeWindow || !string.Equals(Current, beforeCurrent, StringComparison.OrdinalIgnoreCase) || outcome == RefreshOutcome.OwnWindow))
            CancelSettle();
    }

    private void RefreshFromCurrentForeground() => _ = RefreshCore(out _, out _);

    private RefreshOutcome RefreshCore(out nint activeRoot, out bool unresolvedFrame)
    {
        unresolvedFrame = false;
        nint fg = ReadForegroundRoot();
        if (fg == 0)
        {
            SetNone();
            activeRoot = 0;
            return RefreshOutcome.None;
        }

        uint pid = _windows.GetProcessId(fg);
        // DispHub's own windows don't count: the app behind them keeps its profile.
        if (pid == _ownProcessId)
        {
            activeRoot = _window;
            return RefreshOutcome.OwnWindow;
        }

        if (pid == 0 || fg == Volatile.Read(ref _avoidWindow) || _windows.IsInactive(fg))
        {
            SetNone();
            activeRoot = 0;
            return RefreshOutcome.None;
        }

        if (fg == _window && pid == _windowProcessId && Volatile.Read(ref _unresolvedFrame) != fg)
        {
            activeRoot = fg;
            return RefreshOutcome.Active;
        }

        ApplyWindow(fg, pid, out unresolvedFrame);
        activeRoot = fg;
        return RefreshOutcome.Active;
    }

    private void ApplyWindow(nint root, uint rootPid, out bool unresolvedFrame)
    {
        unresolvedFrame = false;
        string? program = _windows.GetProgram(rootPid);
        if (IsApplicationFrameHost(program))
        {
            uint hostedPid = _windows.GetHostedProcessId(root, rootPid);
            if (hostedPid != 0)
            {
                program = _windows.GetProgram(hostedPid);
                Volatile.Write(ref _unresolvedFrame, 0);
            }
            else
            {
                // A packaged app frame whose hosted CoreWindow hasn't attached yet: retry briefly during settle.
                program = null;
                unresolvedFrame = true;
                Volatile.Write(ref _unresolvedFrame, root);
            }
        }
        else
        {
            Volatile.Write(ref _unresolvedFrame, 0);
        }

        Volatile.Write(ref _window, root);
        Volatile.Write(ref _windowProcessId, rootPid);
        if (string.Equals(program, Current, StringComparison.OrdinalIgnoreCase))
            return;
        Current = program;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void SetNone()
    {
        Volatile.Write(ref _window, 0);
        Volatile.Write(ref _windowProcessId, 0);
        Volatile.Write(ref _unresolvedFrame, 0);
        if (Current is null)
            return;
        Current = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private nint ReadForegroundRoot()
    {
        nint raw = _windows.GetForegroundWindow();
        return raw == 0 ? 0 : _windows.GetRootWindow(raw);
    }

    private void StartSettle(nint avoidWindow = 0)
    {
        Volatile.Write(ref _avoidWindow, avoidWindow);
        lock (_timerGate)
        {
            if (_settleTimer is null)
            {
                Volatile.Write(ref _avoidWindow, 0);
                return;
            }
            _settleStep = 0;
            _settleTimer.Change(SettleDelays[0], Timeout.InfiniteTimeSpan);
        }
    }

    private void AdvanceSettle()
    {
        lock (_timerGate)
        {
            if (_settleTimer is null || _settleStep < 0)
                return;
            _settleStep++;
            if (_settleStep < SettleDelays.Length)
            {
                _settleTimer.Change(SettleDelays[_settleStep], Timeout.InfiniteTimeSpan);
            }
            else
            {
                _settleStep = -1;
                Volatile.Write(ref _avoidWindow, 0);
                Volatile.Write(ref _unresolvedFrame, 0);
            }
        }
    }

    private void CancelSettle()
    {
        lock (_timerGate)
        {
            if (_settleStep < 0)
                return;
            _settleStep = -1;
            _settleTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        Volatile.Write(ref _avoidWindow, 0);
        Volatile.Write(ref _unresolvedFrame, 0);
    }

    private static bool IsApplicationFrameHost(string? program) =>
        program is not null &&
        string.Equals(Path.GetFileName(program), "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnEvent(HWINEVENTHOOK hook, uint eventType, HWND hwnd, int objectId, int childId, uint thread, uint time)
    {
        try
        {
            Volatile.Read(ref _instance)?.HandleEvent(eventType, hwnd);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Never let an exception escape into the native caller.
        }
    }

    private enum RefreshOutcome
    {
        None,
        Active,
        OwnWindow,
    }
}

internal sealed unsafe class WindowsWindowSystem : IWindowSystem
{
    public static WindowsWindowSystem Instance { get; } = new();

    public nint GetForegroundWindow() => PInvoke.GetForegroundWindow();

    public nint GetRootWindow(nint window)
    {
        HWND root = PInvoke.GetAncestor((HWND)window, GET_ANCESTOR_FLAGS.GA_ROOT);
        return root.IsNull ? window : root;
    }

    public uint GetProcessId(nint window)
    {
        _ = PInvoke.GetWindowThreadProcessId((HWND)window, out uint processId);
        return processId;
    }

    public bool IsInactive(nint window)
    {
        if (window == 0)
            return true;
        var hwnd = (HWND)window;
        if (PInvoke.IsIconic(hwnd) || !PInvoke.IsWindowVisible(hwnd))
            return true;
        int cloaked = 0;
        return PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(int)).Succeeded && cloaked != 0;
    }

    public string? GetProgram(uint processId) => ForegroundWatcher.GetProgram(processId);

    public uint GetHostedProcessId(nint window, uint hostProcessId)
    {
        var search = new ChildSearch { HostProcessId = hostProcessId };
        _ = PInvoke.EnumChildWindows((HWND)window, &OnChildWindow, (LPARAM)(nint)(&search));
        return search.FoundProcessId;
    }

    private struct ChildSearch
    {
        public uint HostProcessId;
        public uint FoundProcessId;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static BOOL OnChildWindow(HWND child, LPARAM data)
    {
        ChildSearch* search = (ChildSearch*)(nint)data;
        _ = PInvoke.GetWindowThreadProcessId(child, out uint processId);
        if (processId != 0 && processId != search->HostProcessId)
        {
            search->FoundProcessId = processId;
            return false;
        }
        return true;
    }
}
