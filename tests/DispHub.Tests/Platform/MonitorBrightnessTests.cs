// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;
using DispHub.Platform;
using DispHub.Platform.Displays;
using Microsoft.Extensions.Logging.Abstractions;

namespace DispHub.Tests.Platform;

public sealed class MonitorBrightnessTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly MonitorInfo External = new("ext", "\\\\.\\DISPLAY2", "External", false, false, false, "EXT0001");
    private static readonly MonitorInfo Laptop = new("lap", "\\\\.\\DISPLAY1", "Laptop", true, true, false, "LAP0001");
    private static readonly Guid Game = Guid.NewGuid();
    private static readonly Guid Work = Guid.NewGuid();

    private readonly FakeHardware _hardware = new();
    private readonly MonitorBrightness _brightness;
    private volatile IReadOnlyDictionary<string, int>? _originals;

    public MonitorBrightnessTests()
    {
        _hardware.Levels[External.DeviceName] = 60;
        _hardware.Levels[Laptop.DeviceName] = 80;
        _brightness = new MonitorBrightness(_hardware, NullLogger<MonitorBrightness>.Instance);
        _brightness.OriginalsChanged += (_, originals) => _originals = originals;
    }

    public void Dispose() => _brightness.Dispose();

    private int ExternalLevel => _hardware.Levels[External.DeviceName];

    private void Start(Dictionary<string, int>? originals = null)
    {
        _brightness.Start(originals ?? []);
        _brightness.Refresh([External, Laptop]);
        WaitFor(() => _brightness.Levels.Count > 0);
    }

    [Fact]
    public void Refresh_FindsEveryScreenThatAnswers_LaptopScreensToo()
    {
        Start();

        Assert.Equal(60, _brightness.Levels[External.Key]);
        Assert.Equal(80, _brightness.Levels[Laptop.Key]);
    }

    [Fact]
    public void Refresh_LeavesOutScreensThatDoNotAnswer()
    {
        _hardware.Levels.TryRemove(Laptop.DeviceName, out _);

        Start();

        Assert.False(_brightness.Levels.ContainsKey(Laptop.Key));
    }

    [Fact]
    public void Apply_KeepsTheLevelFromBeforeAndPutsItBack()
    {
        Start();

        _brightness.Apply(Wants(30));
        WaitFor(() => ExternalLevel == 30);
        _brightness.Apply(Wants(40));
        WaitFor(() => ExternalLevel == 40);
        Assert.Equal(60, _originals![External.Key]);

        _brightness.Apply(Wants(null));
        WaitFor(() => ExternalLevel == 60);
        WaitFor(() => _originals is { Count: 0 });
        Assert.Equal(80, _hardware.Levels[Laptop.DeviceName]);
    }

    [Fact]
    public void RestoreAll_PutsBackWhatAProfileChanged()
    {
        Start();
        _brightness.Apply(Wants(30));
        WaitFor(() => ExternalLevel == 30);

        Assert.True(_brightness.RestoreAll(Wait));

        Assert.Equal(60, ExternalLevel);
        Assert.Empty(_originals!);
    }

    [Fact]
    public void Dispose_AfterARestoreThatTimedOut_StopsAtOnce()
    {
        Start();
        using var hold = new ManualResetEventSlim(false);
        _hardware.Hold = hold;
        _brightness.Apply(Wants(30));
        WaitFor(() => _hardware.Holding);

        // The monitor is slow to answer as DispHub exits: the restore times out and Dispose comes straight after.
        Assert.False(_brightness.RestoreAll(TimeSpan.FromMilliseconds(50)));
        _ = Task.Delay(100, TestContext.Current.CancellationToken).ContinueWith(_ => hold.Set(), TaskScheduler.Default);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _brightness.Dispose();

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"took {clock.Elapsed}");
        Assert.Equal(60, ExternalLevel);
    }

    [Fact]
    public void RestoreAll_IsFinal()
    {
        Start();
        _brightness.Apply(Wants(30));
        WaitFor(() => ExternalLevel == 30);
        Assert.True(_brightness.RestoreAll(Wait));
        int writes = _hardware.Writes;

        // A display change or a late profile during the exit.
        _brightness.Refresh([External, Laptop]);
        _brightness.Apply(Wants(40));
        _brightness.SetLevel(Laptop.Key, 10);

        Assert.False(SpinWait.SpinUntil(() => _hardware.Writes != writes, TimeSpan.FromMilliseconds(300)));
        Assert.Equal(60, ExternalLevel);
        Assert.Equal(80, _hardware.Levels[Laptop.DeviceName]);
    }

    [Fact]
    public void Start_PutsBackALevelThatACrashLeftChanged()
    {
        _hardware.Levels[External.DeviceName] = 30;

        _brightness.Start(new Dictionary<string, int> { [External.Key] = 75 });
        _brightness.Refresh([External]);

        WaitFor(() => ExternalLevel == 75);
        WaitFor(() => _originals is { Count: 0 });
    }

    [Fact]
    public void SetLevel_ChangesTheMonitorLikeItsButtons()
    {
        Start();

        _brightness.SetLevel(External.Key, 45);

        WaitFor(() => ExternalLevel == 45 && _brightness.Levels[External.Key] == 45);
        Assert.Null(_originals); // nothing to put back: the change was by hand
    }

    [Fact]
    public void AChangeByHand_StaysUntilTheProfileChanges()
    {
        Start();
        _brightness.Apply(Wants(30));
        WaitFor(() => ExternalLevel == 30);

        // The monitor's own buttons, then DispHub reads it again.
        _hardware.Levels[External.DeviceName] = 70;
        _brightness.Reread();
        WaitFor(() => _brightness.Levels[External.Key] == 70);

        _brightness.Apply(Wants(30));
#pragma warning disable S2925 // Verifies the worker does not overwrite the manual level.
        Thread.Sleep(200);
#pragma warning restore S2925
        Assert.Equal(70, ExternalLevel);

        _brightness.Apply(Wants(40));
        WaitFor(() => ExternalLevel == 40);
    }

    [Fact]
    public void TwoProfilesAtTheSameLevel_EachPutsItsLevelBack()
    {
        Start();
        _brightness.Apply(Wants(30, Game));
        WaitFor(() => ExternalLevel == 30);
        _brightness.SetLevel(External.Key, 70);
        WaitFor(() => ExternalLevel == 70);

        _brightness.Apply(Wants(30, Work));

        WaitFor(() => ExternalLevel == 30);
    }

    [Fact]
    public void AProfilesLevel_IsSetEvenWhenTheScreenSeemsToBeThereAlready()
    {
        Start();
        _brightness.Apply(Wants(30, Game));
        WaitFor(() => ExternalLevel == 30);
        _brightness.SetLevel(External.Key, 50);
        WaitFor(() => ExternalLevel == 50);

        // The monitor's own buttons, which a DDC/CI monitor doesn't report.
        _hardware.Levels[External.DeviceName] = 70;
        _brightness.Apply(Wants(50, Work));

        WaitFor(() => ExternalLevel == 50);
    }

    [Fact]
    public void ALevel_IsOnlyOnItsWayOut_WhenADifferentOneIsWaiting()
    {
        Start();
        using var hold = new ManualResetEventSlim(false);
        _hardware.Hold = hold;
        _brightness.Apply(Wants(30));
        WaitFor(() => _hardware.Holding);
        Func<bool> newerWaiting = _hardware.NewerWaiting!;
        Assert.False(newerWaiting());

        // The same again isn't written twice, so the first one still has to be checked.
        _brightness.Apply(Wants(30));
        _brightness.SetLevel(External.Key, 30);
        Assert.False(newerWaiting());
        _brightness.SetLevel(Laptop.Key, 50);
        Assert.False(newerWaiting());

        _brightness.Apply(Wants(45));
        Assert.True(newerWaiting());
        _brightness.Apply(Wants(30));
        Assert.False(newerWaiting());
        _brightness.SetLevel(External.Key, 40);
        Assert.True(newerWaiting());

        hold.Set();
        WaitFor(() => ExternalLevel == 40);
    }

    [Fact]
    public void ALaptopScreen_ReportsItsChanges()
    {
        Start();
        WaitFor(() => _hardware.Watching is not null);

        // Its brightness keys.
        _hardware.Levels[Laptop.DeviceName] = 35;
        _hardware.Watching!();

        WaitFor(() => _brightness.Levels[Laptop.Key] == 35);
    }

    [Fact]
    public void NonInternalScreenAnsweredByWmi_StartsWatchingChanges()
    {
        var dgpuPanel = new MonitorInfo("dgpu-panel", "\\\\.\\DISPLAY5", "NE160WUM-NX2", true, false, false, "BOE0B33");
        var ddc = new FakeHardware();
        var wmi = new FakeHardware { Reports = true };
        wmi.Levels[dgpuPanel.DeviceName] = 74;
        var hardware = new HardwareBrightness(ddc, wmi);

        using var brightness = new MonitorBrightness(hardware, NullLogger<MonitorBrightness>.Instance);
        brightness.Start(new Dictionary<string, int>());
        brightness.Refresh([dgpuPanel]);

        WaitFor(() => brightness.Levels.TryGetValue(dgpuPanel.Key, out int level) && level == 74);
        WaitFor(() => wmi.Watching is not null);

        wmi.Levels[dgpuPanel.DeviceName] = 42;
        wmi.Watching!();
        WaitFor(() => brightness.Levels[dgpuPanel.Key] == 42);
    }

    [Fact]
    public void Requests_AfterDispose_AreIgnored()
    {
        Start();
        _brightness.Dispose();

        _brightness.Refresh([External]);
        _brightness.Apply(Wants(30));
        _brightness.SetLevel(External.Key, 30);
        _brightness.Reread();
        Assert.True(_brightness.RestoreAll(Wait));
        Assert.Equal(60, ExternalLevel);
    }

    private static Dictionary<string, LevelTarget?> Wants(int? percent, Guid? profile = null) =>
        new() { [External.Key] = percent is { } level ? new LevelTarget(profile ?? Game, level) : null };

    private static void WaitFor(Func<bool> condition) =>
        Assert.True(SpinWait.SpinUntil(condition, Wait), "timed out waiting for the brightness thread");

    private sealed class FakeHardware : IHardwareBrightness
    {
        public ConcurrentDictionary<string, int> Levels { get; } = new();

        public HardwareLevel? ReadLevel(MonitorInfo monitor) =>
            Levels.TryGetValue(monitor.DeviceName, out int level) ? new HardwareLevel(level, 100) : null;

        public volatile Action? Watching;

        public bool? Reports { get; init; }

        public bool ReportsChanges(MonitorInfo monitor) => Reports ?? monitor.IsInternal;

        /// <summary>Set to make writes wait, like a slow DDC/CI monitor.</summary>
        public ManualResetEventSlim? Hold { get; set; }

        public volatile bool Holding;

        /// <summary>What the last write was told to ask before checking the level.</summary>
        public volatile Func<bool>? NewerWaiting;

        private int _writes;

        public int Writes => Volatile.Read(ref _writes);

        public bool WriteLevel(MonitorInfo monitor, int percent, Func<bool> newerWaiting)
        {
            Interlocked.Increment(ref _writes);
            NewerWaiting = newerWaiting;
            if (Hold is { } hold)
            {
                Holding = true;
                hold.Wait();
            }
            if (!Levels.ContainsKey(monitor.DeviceName))
                return false;
            Levels[monitor.DeviceName] = percent;
            return true;
        }

        public IDisposable? WatchChanges(Action changed)
        {
            Watching = changed;
            return null;
        }
    }
}
