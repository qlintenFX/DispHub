// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime;
using System.Windows;
using System.Windows.Threading;

namespace DispHub.Services;

/// <summary>
/// DispHub mostly sits in the tray. Once nothing of it is on screen (after startup, when the main window closes and
/// when the on-screen message, quick panel or tray menu goes away), give unused memory back to Windows so the
/// background footprint stays small.
/// </summary>
/// <remarks>
/// Drawing a window touches working memory of WPF's renderer and the graphics driver, a few megabytes each time,
/// which stays in DispHub's working set though nothing uses it until the next window shows. The moment the last one
/// hides is when it becomes unused, so that's when to trim: once, a few seconds after a burst of hotkeys, and never
/// while DispHub just sits there.
/// </remarks>
public static class MemoryTrim
{
    private static DispatcherTimer? _timer;

    public static void Schedule(TimeSpan? delay = null)
    {
        _timer?.Stop();
        _timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = delay ?? TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            // A window still on screen would only draw it all back; the trim waits until it closes or hides.
            if (!AnyWindowShown())
                TrimNow();
        };
        _timer.Start();
    }

    /// <summary>Trims once <paramref name="window"/> hides and nothing else of DispHub is on screen.</summary>
    public static void AfterHiding(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false)
                Schedule();
        };
    }

    public static void TrimNow()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
#pragma warning disable S1215 // Intentional idle memory compaction before trimming the tray app's working set.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        // A closed window's bitmaps and window handles free their native memory in finalizers: let them run, then
        // collect what they held.
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
#pragma warning restore S1215
        Platform.Shell.WindowHelpers.TrimWorkingSet();
    }

    private static bool AnyWindowShown()
    {
        foreach (Window window in Application.Current.Windows)
        {
            if (window.IsVisible)
                return true;
        }
        return false;
    }
}
