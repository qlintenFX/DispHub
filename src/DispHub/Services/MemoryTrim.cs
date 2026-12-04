// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime;
using System.Windows.Threading;

namespace DispHub.Services;

/// <summary>
/// DispHub mostly sits in the tray. After startup and after the window closes, give unused memory back to Windows
/// so the background footprint stays small.
/// </summary>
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
            TrimNow();
        };
        _timer.Start();
    }

    public static void TrimNow()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
#pragma warning disable S1215 // Intentional idle memory compaction before trimming the tray app's working set.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
#pragma warning restore S1215
        Platform.Shell.WindowHelpers.TrimWorkingSet();
    }
}
