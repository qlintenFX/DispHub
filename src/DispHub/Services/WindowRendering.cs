// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace DispHub.Services;

/// <summary>
/// Where DispHub's windows are drawn. The small ones it shows from the tray (on-screen messages, the quick panel, the
/// tray menu) draw on the CPU. On the graphics card they would make WPF create a Direct3D device, and with it the
/// graphics driver starts about 30 threads and keeps tens of megabytes of buffers in DispHub for as long as the device
/// lives. The main window and the walkthrough are large and animated, so they draw on the graphics card while open,
/// and WPF lets go of the device once they close.
/// </summary>
public static class WindowRendering
{
    private static int _largeWindows;

    /// <summary>Call once at start-up, before any window is created.</summary>
    public static void Start()
    {
        _largeWindows = 0;
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
    }

    /// <summary>
    /// The main window or the walkthrough is about to be created: windows created from now on draw on the graphics
    /// card. Call before the window's handle exists, and <see cref="LargeWindowClosed"/> once it has closed.
    /// </summary>
    public static void LargeWindowOpening()
    {
        if (_largeWindows++ == 0)
            RenderOptions.ProcessRenderMode = RenderMode.Default;
    }

    public static void LargeWindowClosed()
    {
        if (_largeWindows > 0 && --_largeWindows == 0)
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
    }

    /// <summary>
    /// Keeps a window that DispHub creates once and keeps, such as the on-screen message, on the CPU, even when it's
    /// first created while the main window is open.
    /// </summary>
    public static void KeepOnCpu(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.SourceInitialized += (_, _) =>
        {
            if (HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.CompositionTarget is { } target)
                target.RenderMode = RenderMode.SoftwareOnly;
        };
    }
}
