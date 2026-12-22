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
    public int Percent => Maximum <= 0 ? 0 : (int)Math.Round(Current * 100.0 / Maximum);
}

/// <summary>
/// A screen's own brightness (what its buttons or brightness keys change). Exists so the logic around it can be
/// tested.
/// </summary>
public interface IHardwareBrightness
{
    /// <summary>Null when the screen doesn't answer: DDC/CI off in its menu, some docks and adapters, older laptops.</summary>
    HardwareLevel? ReadLevel(MonitorInfo monitor);

    /// <summary>
    /// Sets the level and, where a screen can lose a change, checks that it arrived.
    /// </summary>
    /// <param name="newerWaiting">
    /// True once another level for this screen is waiting: this one is on its way out, so it needn't be checked and a
    /// slider being dragged stays smooth.
    /// </param>
    bool WriteLevel(MonitorInfo monitor, int percent, Func<bool> newerWaiting);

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

    public HardwareLevel? ReadLevel(MonitorInfo monitor)
    {
        if (_backends.TryGetValue(monitor.Key, out IHardwareBrightness? cached))
        {
            if (cached.ReadLevel(monitor) is { } level)
                return level;
            _backends.TryRemove(monitor.Key, out _);
            if (!monitor.IsInternal)
            {
                IHardwareBrightness other = ReferenceEquals(cached, _monitors) ? _panel : _monitors;
                return TryRead(other, monitor);
            }
            return null;
        }

        if (monitor.IsInternal)
            return TryRead(_panel, monitor);
        return TryRead(_monitors, monitor) ?? TryRead(_panel, monitor);
    }

    public bool WriteLevel(MonitorInfo monitor, int percent, Func<bool> newerWaiting)
    {
        if (_backends.TryGetValue(monitor.Key, out IHardwareBrightness? cached))
            return cached.WriteLevel(monitor, percent, newerWaiting);
        if (monitor.IsInternal)
            return TryWrite(_panel, monitor, percent, newerWaiting);
        return TryWrite(_monitors, monitor, percent, newerWaiting) || TryWrite(_panel, monitor, percent, newerWaiting);
    }

    public IDisposable? WatchChanges(Action changed) => _panel.WatchChanges(changed);

    public bool ReportsChanges(MonitorInfo monitor) =>
        _backends.TryGetValue(monitor.Key, out IHardwareBrightness? cached)
            ? cached.ReportsChanges(monitor)
            : monitor.IsInternal;

    private HardwareLevel? TryRead(IHardwareBrightness backend, MonitorInfo monitor)
    {
        if (backend.ReadLevel(monitor) is not { } level)
            return null;
        _backends[monitor.Key] = backend;
        return level;
    }

    private bool TryWrite(IHardwareBrightness backend, MonitorInfo monitor, int percent, Func<bool> newerWaiting)
    {
        if (!backend.WriteLevel(monitor, percent, newerWaiting))
            return false;
        _backends[monitor.Key] = backend;
        return true;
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

    public bool ReportsChanges(MonitorInfo monitor) => false;

    public HardwareLevel? ReadLevel(MonitorInfo monitor)
    {
        HardwareLevel? level = WithMonitor<HardwareLevel?>(monitor.DeviceName, null, handle => DdcConversation.Read(new Channel(handle)));
        if (level is { } known)
            _maximums[monitor.Key] = known.Maximum;
        return level;
    }

    public bool WriteLevel(MonitorInfo monitor, int percent, Func<bool> newerWaiting)
    {
        if (!_maximums.TryGetValue(monitor.Key, out int maximum))
        {
            if (ReadLevel(monitor) is not { } level)
                return false;
            maximum = level.Maximum;
        }
        return WithMonitor(monitor.DeviceName, false, handle => DdcConversation.Write(new Channel(handle), percent, maximum, newerWaiting));
    }

    private sealed class Channel(HANDLE handle) : IDdcChannel
    {
        public unsafe HardwareLevel? Read(out bool never)
        {
            uint current = 0, maximum = 0;
            if (PInvoke.GetVCPFeatureAndVCPFeatureReply(handle, Luminance, null, &current, &maximum) != 0)
            {
                never = false;
                return maximum == 0 ? null : new HardwareLevel((int)current, (int)maximum);
            }
            int error = Marshal.GetLastPInvokeError();
            never = error == HRESULT.ERROR_GRAPHICS_I2C_NOT_SUPPORTED.Value
                || error == HRESULT.ERROR_GRAPHICS_I2C_DEVICE_DOES_NOT_EXIST.Value
                || error == HRESULT.ERROR_GRAPHICS_DDCCI_VCP_NOT_SUPPORTED.Value;
            return null;
        }

        public bool Write(int value) => PInvoke.SetVCPFeature(handle, Luminance, (uint)value) != 0;

        public void Pause(int milliseconds) => Thread.Sleep(milliseconds);
    }

    /// <summary>Runs <paramref name="action"/> on the first physical monitor behind a GDI device such as \.\DISPLAY2.</summary>
    private static T WithMonitor<T>(string deviceName, T fallback, Func<HANDLE, T> action)
    {
        if (FindMonitor(deviceName) is not { } monitor ||
            !PInvoke.GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out uint count) || count == 0)
        {
            return fallback;
        }
        var physical = new PHYSICAL_MONITOR[count];
        if (!PInvoke.GetPhysicalMonitorsFromHMONITOR(monitor, physical))
            return fallback;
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
