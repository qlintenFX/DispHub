// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.Accessibility;

namespace DispHub.Platform.Shell;

public interface IForegroundWatcher : IDisposable
{
    /// <summary>Full path of the foreground program's executable (or just its file name), or null if unknown.</summary>
    string? Current { get; }

    /// <summary>
    /// The foreground window is minimised. Windows can leave a minimised window in front (when it finds nothing else
    /// to activate, or when the focus comes back to it from a menu), but nothing of it is on screen.
    /// </summary>
    bool IsMinimised { get; }

    /// <summary>Raised on the UI thread when a different program comes to the foreground, or it's minimised or restored.</summary>
    event EventHandler? Changed;

    void Start();
}

/// <summary>
/// Watches which program is in the foreground for per-app profiles. Hooks EVENT_SYSTEM_FOREGROUND, and
/// EVENT_SYSTEM_MINIMIZESTART and MINIMIZEEND because a window minimised or restored while in front doesn't report
/// the first. Out of context: hooking frequent events causes frame-time spikes in games on recent NVIDIA drivers.
/// Windows can still miss an event, for example while a game switches to full screen, so a check once a second
/// compares the foreground window off the UI thread and only reports when it differs.
/// Must be started on a thread with a message loop (the UI thread).
/// </summary>
public sealed unsafe class ForegroundWatcher : IForegroundWatcher
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);
    private static ForegroundWatcher? _instance;
    private readonly ForegroundState _state = new((uint)Environment.ProcessId, GetProgram);
    private UnhookWinEventSafeHandle? _foregroundHook;
    private UnhookWinEventSafeHandle? _minimizeHook;
    private Timer? _timer;
    private SynchronizationContext? _ui;

    public string? Current => _state.Program;

    public bool IsMinimised => _state.IsMinimised;

    public event EventHandler? Changed;

    public void Start()
    {
        if (_foregroundHook is not null)
            return;
        Volatile.Write(ref _instance, this);
        _ui = SynchronizationContext.Current;
        _foregroundHook = Hook(PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND);
        _minimizeHook = Hook(PInvoke.EVENT_SYSTEM_MINIMIZESTART, PInvoke.EVENT_SYSTEM_MINIMIZEEND);
        _timer = new Timer(_ => CheckInBackground(), null, CheckInterval, CheckInterval);
        Update(PInvoke.GetForegroundWindow());
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
        _foregroundHook?.Dispose();
        _foregroundHook = null;
        _minimizeHook?.Dispose();
        _minimizeHook = null;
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
    private static string? GetProgram(uint processId)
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

    private static UnhookWinEventSafeHandle Hook(uint first, uint last) =>
        PInvoke.SetWinEventHook(first, last, null, &OnEvent, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT | PInvoke.WINEVENT_SKIPOWNPROCESS);

    /// <summary>
    /// Runs on a pool thread: cheap calls only, and the UI thread is woken only when something changed. It looks
    /// again once there, as the foreground may have moved on and its event been handled in the meantime.
    /// </summary>
    private void CheckInBackground()
    {
        HWND window = PInvoke.GetForegroundWindow();
        if (!window.IsNull && _state.Differs(ProcessOf(window), PInvoke.IsIconic(window)))
            _ui?.Post(_ => Update(PInvoke.GetForegroundWindow()), null);
    }

    /// <summary>
    /// The process a window belongs to. A Store app's window is a frame that belongs to ApplicationFrameHost, with the
    /// app's own window inside it; that one says which app it is. A minimised Store app leaves its frame empty.
    /// </summary>
    internal static uint ProcessOf(HWND window)
    {
        _ = PInvoke.GetWindowThreadProcessId(StoreAppIn(window), out uint processId);
        return processId;
    }

    /// <summary>The app's own window inside a Store app's frame, or else <paramref name="window"/> itself.</summary>
    internal static HWND StoreAppIn(HWND window)
    {
        Span<char> name = stackalloc char[32];
        int length = PInvoke.GetClassName(window, name);
        if (!name[..length].SequenceEqual(StoreAppFrame))
            return window;
        HWND app = PInvoke.FindWindowEx(window, HWND.Null, StoreAppWindow, null);
        return app.IsNull ? window : app;
    }

    internal const string StoreAppFrame = "ApplicationFrameWindow";
    internal const string StoreAppWindow = "Windows.UI.Core.CoreWindow";

    /// <summary>
    /// The window to look at after an event: the one in front now, not the one the event names. Events arrive late, and
    /// after Alt+Tab Windows 11 reports its switcher in front once the chosen window already is; a restored window isn't
    /// always the foreground one yet either. While a window minimises there can be no foreground window for a moment;
    /// if it was the one in front, it's what to look at.
    /// </summary>
    internal static nint WindowToCheck(uint eventType, nint eventWindow, nint foreground, bool eventWindowWasInFront) =>
        foreground == 0 && eventType == PInvoke.EVENT_SYSTEM_MINIMIZESTART && eventWindowWasInFront ? eventWindow : foreground;

    private void Update(HWND window)
    {
        if (!window.IsNull && _state.See(ProcessOf(window), PInvoke.IsIconic(window)))
            Changed?.Invoke(this, EventArgs.Empty);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnEvent(HWINEVENTHOOK hook, uint eventType, HWND hwnd, int objectId, int childId, uint thread, uint time)
    {
        try
        {
            if (Volatile.Read(ref _instance) is not { } watcher)
                return;
            HWND foreground = PInvoke.GetForegroundWindow();
            bool wasInFront = foreground.IsNull && ProcessOf(hwnd) == watcher._state.ProcessId;
            watcher.Update((HWND)WindowToCheck(eventType, hwnd, foreground, wasInFront));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Never let an exception escape into the native caller.
        }
    }
}

/// <summary>
/// What <see cref="ForegroundWatcher"/> last saw in front, apart from Windows so it can be tested. UI thread only, but
/// for <see cref="Differs"/>: the process and whether its window is minimised are kept in one number, which the
/// background check compares without a lock.
/// </summary>
internal sealed class ForegroundState(uint ownProcessId, Func<uint, string?> programOf)
{
    private long _seen;

    /// <summary>Full path of the program in front (or its file name), or null if unknown.</summary>
    public string? Program { get; private set; }

    /// <summary>Its window is minimised, though still the foreground window.</summary>
    public bool IsMinimised { get; private set; }

    /// <summary>The process last seen in front.</summary>
    public uint ProcessId { get; private set; }

    /// <summary>Whether <see cref="See"/> would take this in. Safe on any thread.</summary>
    public bool Differs(uint processId, bool minimised) => Counts(processId) && Pack(processId, minimised) != Volatile.Read(ref _seen);

    /// <summary>Takes in the foreground window's process and state; true when the program or its state changed.</summary>
    public bool See(uint processId, bool minimised)
    {
        // DispHub's own windows don't count: the app behind them keeps its profile.
        if (!Counts(processId) || Pack(processId, minimised) == _seen)
            return false;
        Volatile.Write(ref _seen, Pack(processId, minimised));
        // Restored or minimised, it's the same program: no need to ask Windows for its path again.
        string? program = processId == ProcessId ? Program : programOf(processId);
        ProcessId = processId;
        if (minimised == IsMinimised && string.Equals(program, Program, StringComparison.OrdinalIgnoreCase))
            return false;
        (Program, IsMinimised) = (program, minimised);
        return true;
    }

    private bool Counts(uint processId) => processId != 0 && processId != ownProcessId;

    private static long Pack(uint processId, bool minimised) => ((long)processId << 1) | (minimised ? 1L : 0L);
}
