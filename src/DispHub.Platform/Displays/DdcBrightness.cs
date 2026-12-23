// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace DispHub.Platform.Displays;

/// <summary>A monitor's own brightness setting: the current value and the highest it takes.</summary>
public readonly record struct HardwareLevel(int Current, int Maximum)
{
    public int Percent => Maximum <= 0 ? 0 : Math.Clamp((int)Math.Round(Current * 100.0 / Maximum), 0, 100);
}

/// <summary>Result of reading a screen's own brightness.</summary>
public readonly record struct HardwareReadResult(HardwareLevel? Level, bool Unsupported = false, int ErrorCode = 0);

/// <summary>
/// Result of writing a screen's own brightness. <paramref name="SkippedVerification"/> is true when verification was
/// skipped because a newer value was already waiting (mid-drag); <paramref name="ActualPercent"/> carries the real
/// level read back from the monitor when known (e.g. coarse steps or a locked monitor).
/// </summary>
public readonly record struct HardwareWriteResult(
    bool Succeeded,
    bool SkippedVerification = false,
    int? ActualPercent = null,
    int ErrorCode = 0);

/// <summary>
/// A screen's own brightness (what its buttons or brightness keys change). Exists so the logic around it can be
/// tested.
/// </summary>
public interface IHardwareBrightness
{
    /// <summary>Reads the current brightness, distinguishing unsupported screens from transient failures.</summary>
    HardwareReadResult ReadLevel(MonitorInfo monitor);

    /// <summary>
    /// Sets the level and, where a screen can lose a change, checks that it arrived.
    /// </summary>
    /// <param name="newerWaiting">
    /// True once another level for this screen is waiting: this one is on its way out, so it needn't be checked and a
    /// slider being dragged stays smooth.
    /// </param>
    HardwareWriteResult WriteLevel(MonitorInfo monitor, int percent, Func<bool> newerWaiting);

    /// <summary>
    /// Calls <paramref name="changed"/> whenever a screen's level changes, also outside DispHub (brightness keys,
    /// Windows' slider), until the result is disposed. Null when the screens can't tell, as DDC/CI monitors can't.
    /// </summary>
    IDisposable? WatchChanges(Action changed) => null;

    /// <summary>True when <paramref name="monitor"/> reports outside brightness changes (a laptop screen over WMI).</summary>
    bool ReportsChanges(MonitorInfo monitor) => monitor.IsInternal;
}

/// <summary>A laptop's own screen through Windows (WMI), other monitors over DDC/CI with a WMI fallback for dGPU-routed panels.</summary>
public sealed class HardwareBrightness : IHardwareBrightness
{
    private readonly IHardwareBrightness _monitors;
    private readonly IHardwareBrightness _panel;
    private readonly ConcurrentDictionary<string, IHardwareBrightness> _backends = new(StringComparer.OrdinalIgnoreCase);

    public HardwareBrightness()
        : this(new DdcBrightness(), new PanelBrightness())
    {
    }

    internal HardwareBrightness(IHardwareBrightness monitors, IHardwareBrightness panel)
    {
        _monitors = monitors;
        _panel = panel;
    }

    public HardwareReadResult ReadLevel(MonitorInfo monitor)
    {
        if (_backends.TryGetValue(monitor.Key, out IHardwareBrightness? cached))
        {
            HardwareReadResult result = cached.ReadLevel(monitor);
            if (result.Level is not null)
                return result;
            _backends.TryRemove(monitor.Key, out _);
            if (!monitor.IsInternal)
            {
                IHardwareBrightness other = ReferenceEquals(cached, _monitors) ? _panel : _monitors;
                HardwareReadResult fallback = TryRead(other, monitor);
                if (fallback.Level is not null)
                    return fallback;
                return new HardwareReadResult(null, result.Unsupported && fallback.Unsupported, result.ErrorCode != 0 ? result.ErrorCode : fallback.ErrorCode);
            }
            return result;
        }

        if (monitor.IsInternal)
            return TryRead(_panel, monitor);
        HardwareReadResult ddc = TryRead(_monitors, monitor);
        if (ddc.Level is not null)
            return ddc;
        HardwareReadResult wmi = TryRead(_panel, monitor);
        if (wmi.Level is not null)
            return wmi;
        return new HardwareReadResult(null, ddc.Unsupported && wmi.Unsupported, ddc.ErrorCode != 0 ? ddc.ErrorCode : wmi.ErrorCode);
    }

    public HardwareWriteResult WriteLevel(MonitorInfo monitor, int percent, Func<bool> newerWaiting)
    {
        if (_backends.TryGetValue(monitor.Key, out IHardwareBrightness? cached))
            return cached.WriteLevel(monitor, percent, newerWaiting);
        if (monitor.IsInternal)
            return TryWrite(_panel, monitor, percent, newerWaiting);
        HardwareWriteResult ddc = TryWrite(_monitors, monitor, percent, newerWaiting);
        if (ddc.Succeeded)
            return ddc;
        HardwareWriteResult wmi = TryWrite(_panel, monitor, percent, newerWaiting);
        return wmi.Succeeded ? wmi : ddc;
    }

    public IDisposable? WatchChanges(Action changed) => _panel.WatchChanges(changed);

    public bool ReportsChanges(MonitorInfo monitor) =>
        _backends.TryGetValue(monitor.Key, out IHardwareBrightness? cached)
            ? cached.ReportsChanges(monitor)
            : monitor.IsInternal;

    private HardwareReadResult TryRead(IHardwareBrightness backend, MonitorInfo monitor)
    {
        HardwareReadResult result = backend.ReadLevel(monitor);
        if (result.Level is not null)
            _backends[monitor.Key] = backend;
        return result;
    }

    private HardwareWriteResult TryWrite(IHardwareBrightness backend, MonitorInfo monitor, int percent, Func<bool> newerWaiting)
    {
        HardwareWriteResult result = backend.WriteLevel(monitor, percent, newerWaiting);
        if (result.Succeeded)
            _backends[monitor.Key] = backend;
        return result;
    }
}

/// <summary>
/// Monitor brightness over DDC/CI (VCP code 0x10, luminance), as Twinkle Tray and Monitorian do it. Each message can
/// take 50 to 200 ms, so it runs on its own thread, never on the UI or colour thread. <see cref="DdcConversation"/>
/// decides what is said when.
/// </summary>
public sealed class DdcBrightness : IHardwareBrightness
{
    private const byte Luminance = 0x10;

    // What each monitor calls its full brightness, so that setting a level doesn't start with a question.
    private readonly ConcurrentDictionary<string, int> _maximums = new(StringComparer.OrdinalIgnoreCase);

    // When the last DDC/CI call on each monitor finished (Environment.TickCount64), to pace subsequent commands.
    private readonly ConcurrentDictionary<string, long> _lastActivity = new(StringComparer.OrdinalIgnoreCase);

    // Monitors whose DDC/CI line recently errored and should be resynced before streaming drag writes.
    private readonly ConcurrentDictionary<string, bool> _needsResync = new(StringComparer.OrdinalIgnoreCase);

    public bool ReportsChanges(MonitorInfo monitor) => false;

    public HardwareReadResult ReadLevel(MonitorInfo monitor) =>
        WithMonitor(
            monitor.DeviceName,
            error => new HardwareReadResult(null, Unsupported: false, ErrorCode: error),
            handle =>
            {
                HardwareLevel? level = DdcConversation.Read(new Channel(handle, monitor.Key, _lastActivity), out bool unsupported, out int errorCode);
                if (level is { } known)
                {
                    _maximums[monitor.Key] = known.Maximum;
                    _needsResync[monitor.Key] = false;
                    return new HardwareReadResult(known);
                }
                if (!unsupported)
                    _needsResync[monitor.Key] = true;
                return new HardwareReadResult(null, unsupported, errorCode);
            });

    public HardwareWriteResult WriteLevel(MonitorInfo monitor, int percent, Func<bool> newerWaiting)
    {
        if (!_maximums.TryGetValue(monitor.Key, out int maximum))
        {
            HardwareReadResult read = ReadLevel(monitor);
            if (read.Level is not { } level)
                return new HardwareWriteResult(Succeeded: false, ErrorCode: read.ErrorCode);
            maximum = level.Maximum;
        }
        bool needsResync = _needsResync.GetValueOrDefault(monitor.Key);
        DdcWriteOutcome outcome = WithMonitor(
            monitor.DeviceName,
            error => new DdcWriteOutcome(Succeeded: false, ErrorCode: error),
            handle => DdcConversation.Write(new Channel(handle, monitor.Key, _lastActivity), percent, maximum, newerWaiting, ref needsResync));
        _needsResync[monitor.Key] = needsResync;
        return new HardwareWriteResult(outcome.Succeeded, outcome.SkippedVerification, outcome.ActualPercent, outcome.ErrorCode);
    }

    internal static DdcError ClassifyError(int error)
    {
        if (error == HRESULT.ERROR_GRAPHICS_I2C_NOT_SUPPORTED.Value
            || error == HRESULT.ERROR_GRAPHICS_I2C_DEVICE_DOES_NOT_EXIST.Value
            || error == HRESULT.ERROR_GRAPHICS_DDCCI_VCP_NOT_SUPPORTED.Value)
        {
            return DdcError.Unsupported;
        }
        if (error == HRESULT.ERROR_GRAPHICS_I2C_ERROR_TRANSMITTING_DATA.Value
            || error == HRESULT.ERROR_GRAPHICS_I2C_ERROR_RECEIVING_DATA.Value)
        {
            return DdcError.BusBusy;
        }
        if (error == HRESULT.ERROR_GRAPHICS_DDCCI_INVALID_MESSAGE_COMMAND.Value
            || error == HRESULT.ERROR_GRAPHICS_DDCCI_INVALID_MESSAGE_LENGTH.Value
            || error == HRESULT.ERROR_GRAPHICS_DDCCI_INVALID_MESSAGE_CHECKSUM.Value
            || error == HRESULT.ERROR_GRAPHICS_DDCCI_INVALID_DATA.Value)
        {
            return DdcError.Desynced;
        }
        if (error == HRESULT.ERROR_GRAPHICS_MONITOR_NO_LONGER_EXISTS.Value)
            return DdcError.Disconnected;
        return DdcError.Other;
    }

    private sealed class Channel(HANDLE handle, string monitorKey, ConcurrentDictionary<string, long> lastActivity) : IDdcChannel
    {
        public unsafe DdcReadReply Read()
        {
            uint current = 0, maximum = 0;
            int ok;
            try
            {
                ok = PInvoke.GetVCPFeatureAndVCPFeatureReply(handle, Luminance, null, &current, &maximum);
            }
            finally
            {
                lastActivity[monitorKey] = Environment.TickCount64;
            }
            if (ok != 0)
            {
                if (maximum == 0 || current > maximum)
                    return new DdcReadReply(null, DdcError.Desynced);
                return new DdcReadReply(new HardwareLevel((int)current, (int)maximum), DdcError.None);
            }
            int error = Marshal.GetLastPInvokeError();
            return new DdcReadReply(null, ClassifyError(error), error);
        }

        public bool Write(int value, out DdcError error, out int errorCode)
        {
            int ok;
            try
            {
                ok = PInvoke.SetVCPFeature(handle, Luminance, (uint)value);
            }
            finally
            {
                lastActivity[monitorKey] = Environment.TickCount64;
            }
            if (ok != 0)
            {
                error = DdcError.None;
                errorCode = 0;
                return true;
            }
            errorCode = Marshal.GetLastPInvokeError();
            error = ClassifyError(errorCode);
            return false;
        }

        public unsafe void FlushCapabilities()
        {
            try
            {
                uint length = 0;
                PInvoke.GetCapabilitiesStringLength(handle, &length);
            }
            finally
            {
                lastActivity[monitorKey] = Environment.TickCount64;
            }
        }

        public void Rest(int milliseconds)
        {
            if (lastActivity.TryGetValue(monitorKey, out long last))
            {
                long elapsed = Environment.TickCount64 - last;
                if (elapsed < milliseconds)
                    Thread.Sleep((int)(milliseconds - elapsed));
            }
        }

        public void Pause(int milliseconds) => Thread.Sleep(milliseconds);
    }

    /// <summary>Runs <paramref name="action"/> on the first physical monitor behind a GDI device such as \.\DISPLAY2.</summary>
    private static T WithMonitor<T>(string deviceName, Func<int, T> onError, Func<HANDLE, T> action)
    {
        if (FindMonitor(deviceName) is not { } monitor)
            return onError(0);
        if (!PInvoke.GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out uint count) || count == 0)
            return onError(Marshal.GetLastPInvokeError());
        var physical = new PHYSICAL_MONITOR[count];
        if (!PInvoke.GetPhysicalMonitorsFromHMONITOR(monitor, physical))
            return onError(Marshal.GetLastPInvokeError());
        try
        {
            return action(physical[0].hPhysicalMonitor);
        }
        finally
        {
            PInvoke.DestroyPhysicalMonitors(physical);
        }
    }

    private static unsafe HMONITOR? FindMonitor(string deviceName)
    {
        var monitors = new List<HMONITOR>();
        GCHandle list = GCHandle.Alloc(monitors);
        try
        {
            PInvoke.EnumDisplayMonitors(HDC.Null, null, &Collect, (LPARAM)GCHandle.ToIntPtr(list));
        }
        finally
        {
            list.Free();
        }

        foreach (HMONITOR monitor in monitors)
        {
            var info = new MONITORINFOEXW();
            info.monitorInfo.cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>();
            if (PInvoke.GetMonitorInfo(monitor, (MONITORINFO*)&info) &&
                string.Equals(info.szDevice.ToString(), deviceName, StringComparison.OrdinalIgnoreCase))
            {
                return monitor;
            }
        }
        return null;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe BOOL Collect(HMONITOR monitor, HDC dc, RECT* clip, LPARAM data)
    {
        try
        {
            ((List<HMONITOR>)GCHandle.FromIntPtr(data).Target!).Add(monitor);
        }
        catch
        {
            // Never let a managed exception unwind across the native EnumDisplayMonitors callback boundary.
        }
        return true;
    }
}
