// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Platform.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace DispHub.Platform.Displays;

/// <summary>
/// A laptop screen's brightness set in the active power plan, as Windows' own slider sets it. Through WMI, Windows
/// can drop a change that comes while it still applies the one before (every other profile switch on a Lenovo OLED
/// laptop): WMI then reports the new level while the screen and Windows' slider keep the old one, and asking for the
/// same level again changes nothing. Through the power plan every change lands, however quick the switches.
/// </summary>
internal static unsafe class PowerPlanBrightness
{
    // GUID_VIDEO_SUBGROUP and GUID_DEVICE_POWER_POLICY_VIDEO_BRIGHTNESS ("Display brightness").
    private static readonly Guid VideoSubgroup = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid DisplayBrightness = new("aded5e82-b909-4619-9949-f5d71dac0bcb");

    /// <summary>
    /// Sets the brightness for the power source in use, as the slider does, and applies it. False when the plan
    /// can't be changed (a policy may lock it), for WMI to try instead.
    /// </summary>
    public static bool TrySet(int percent)
    {
        Guid* active = null;
        if (PInvoke.PowerGetActiveScheme(default, &active) != WIN32_ERROR.NO_ERROR || active == null)
            return false;
        try
        {
            Guid scheme = *active, subgroup = VideoSubgroup, setting = DisplayBrightness;
            uint level = (uint)Math.Clamp(percent, 0, 100);
            // Both return a Win32 error code, one of them as a plain number.
            WIN32_ERROR written = PowerSource.OnBattery()
                ? (WIN32_ERROR)PInvoke.PowerWriteDCValueIndex(default, &scheme, &subgroup, &setting, level)
                : PInvoke.PowerWriteACValueIndex(default, &scheme, &subgroup, &setting, level);
            return written == WIN32_ERROR.NO_ERROR && PInvoke.PowerSetActiveScheme(default, &scheme) == WIN32_ERROR.NO_ERROR;
        }
        finally
        {
            PInvoke.LocalFree((HLOCAL)active);
        }
    }
}
