// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime;
using System.Windows.Threading;

namespace DispHub.Services;

/// <summary>
/// DispHub mostly sits in the tray. After startup and after any window, flyout, menu or on-screen message closes,
/// give unused memory back to Windows so the background footprint stays small.
/// </summary>
public static class MemoryTrim
{
    private static readonly TimeSpan DefaultDelay = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan FinalizerDelay = TimeSpan.FromSeconds(1);

    private static DispatcherTimer? _timer;
    private static Func<bool>? _canTrim;

    internal static bool IsPending => _timer is not null;

    /// <summary>Sets the guard checked before trimming (false while any DispHub window or menu is open, or while exiting).</summary>
    public static void SetCanTrim(Func<bool>? canTrim) => _canTrim = canTrim;

    /// <summary>Stops any scheduled trim, e.g. when a window, panel or menu opens.</summary>
    public static void Cancel()
    {
        _timer?.Stop();
        _timer = null;
    }

    /// <summary>
    /// Schedules a two-phase idle trim: first an aggressive collection so finalisers for closed windows, bitmaps and
    /// COM wrappers run off the UI thread, then a second compacting collection and <c>EmptyWorkingSet</c>. Waiting
    /// a few seconds first also lets the graphics driver release closed-window staging buffers before trimming.
    /// </summary>
    public static void Schedule(TimeSpan? delay = null)
    {
        Cancel();
        if (_canTrim?.Invoke() == false)
            return;

        DispatcherTimer first = new(DispatcherPriority.ApplicationIdle) { Interval = delay ?? DefaultDelay };
        first.Tick += (_, _) =>
        {
            first.Stop();
            if (!ReferenceEquals(_timer, first))
                return;
            _timer = null;
            if (_canTrim?.Invoke() == false)
                return;

            CollectFull();

            DispatcherTimer second = new(DispatcherPriority.ApplicationIdle) { Interval = FinalizerDelay };
            second.Tick += (_, _) =>
            {
                second.Stop();
                if (!ReferenceEquals(_timer, second))
                    return;
                _timer = null;
                if (_canTrim?.Invoke() == false)
                    return;
                TrimNow();
            };
            _timer = second;
            second.Start();
        };
        _timer = first;
        first.Start();
    }

    public static void TrimNow()
    {
        CollectFull();
        Platform.Shell.WindowHelpers.TrimWorkingSet();
    }

    private static void CollectFull()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
#pragma warning disable S1215 // Intentional idle memory compaction before trimming the tray app's working set.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
#pragma warning restore S1215
    }
}
