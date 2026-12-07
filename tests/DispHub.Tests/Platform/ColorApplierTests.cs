// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Core.Color;
using DispHub.Core.Config;
using DispHub.Platform;
using DispHub.Platform.Displays;
using DispHub.Platform.Gamma;
using DispHub.Platform.Vibrance;
using DispHub.Tests.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace DispHub.Tests.Platform;

public sealed class ColorApplierTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly ColorSettings Warm = new(TemperatureK: 4000);
    private const string Display1 = "\\\\.\\DISPLAY1";
    private const string UnpluggedKey = "\\\\?\\display#unplugged";

    private readonly TempDirectory _dir = new();
    private readonly FakeBackend _backend = new();
    private readonly ColorApplier _applier;

    public ColorApplierTests()
    {
        _applier = new ColorApplier(_backend, JournalPath, NullLogger<ColorApplier>.Instance, idleTime: () => TimeSpan.Zero);
    }

    private string JournalPath => Path.Combine(_dir.Path, "restore.json");

    public void Dispose()
    {
        _applier.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void Apply_FirstChange_JournalsOriginalBeforeSetting()
    {
        _backend.Ramps["\\\\.\\DISPLAY1"] = Calibrated();
        // What is on disk at the moment of the first change: a crash right after it must still find the original.
        RestoreJournalData? journalAtFirstSet = null;
        int sets = 0;
        _backend.BeforeSet = () =>
        {
            if (sets++ == 0)
                journalAtFirstSet = JsonFiles.ReadJournal(JournalPath);
        };
        _applier.Start();

        Apply(Warm);
        WaitFor(() => _backend.SetCalls > 0);

        Assert.NotNull(journalAtFirstSet);
        GammaRamp? original = GammaRamp.FromBase64(journalAtFirstSet.Monitors[FakeBackend.MonitorKey].Ramp);
        Assert.True(Calibrated().ApproximatelyEquals(original!, 0));
    }

    [Fact]
    public void RestoreAll_PutsBackOriginalAndDeletesJournal()
    {
        _backend.Ramps["\\\\.\\DISPLAY1"] = Calibrated();
        _applier.Start();
        Apply(Warm);
        WaitFor(() => _backend.SetCalls > 0);

        Assert.True(_applier.RestoreAll(Wait));

        Assert.True(Calibrated().ApproximatelyEquals(_backend.Ramps["\\\\.\\DISPLAY1"], 0));
        Assert.False(File.Exists(JournalPath));
    }

    [Fact]
    public void RestoreAll_IsFinal_ADisplayChangeDuringTheExitPutsNothingBack()
    {
        _backend.Ramps["\\\\.\\DISPLAY1"] = Calibrated();
        _applier.Start();
        Apply(Warm);
        WaitFor(() => _backend.SetCalls == 1);
        Assert.True(_applier.RestoreAll(Wait));
        int calls = _backend.SetCalls;

        _applier.RefreshDisplays();
        _applier.Reapply();
        Apply(new ColorSettings(TemperatureK: 3000));
        Assert.True(_applier.RestoreAll(Wait)); // barrier: everything before it was handled

        Assert.Equal(calls, _backend.SetCalls);
        Assert.True(Calibrated().ApproximatelyEquals(_backend.Ramps["\\\\.\\DISPLAY1"], 0));
        Assert.False(File.Exists(JournalPath));
        Assert.Equal(Timeout.InfiniteTimeSpan, _applier.UntilNextCheck());
    }

    [Fact]
    public void RestoreAll_ThatFails_KeepsTheOriginalForTheNextStart()
    {
        _backend.Ramps[Display1] = Calibrated();
        _applier.Start();
        Apply(Warm);
        WaitFor(() => _backend.SetCalls == 1);

        _backend.FailSets = true;
        Assert.False(_applier.RestoreAll(Wait));
        _applier.Dispose();

        RestoreJournalData? journal = JsonFiles.ReadJournal(JournalPath);
        Assert.NotNull(journal);
        Assert.True(Calibrated().ApproximatelyEquals(GammaRamp.FromBase64(journal.Monitors[FakeBackend.MonitorKey].Ramp)!, 0));

        // The next start, straight to exit: the calibrated colours come back.
        _backend.FailSets = false;
        using var next = new ColorApplier(_backend, JournalPath, NullLogger<ColorApplier>.Instance, idleTime: () => TimeSpan.Zero);
        next.Start();
        Assert.True(next.RestoreAll(Wait));
        Assert.True(Calibrated().ApproximatelyEquals(_backend.Ramps[Display1], 0));
        Assert.False(File.Exists(JournalPath));
    }

    [Fact]
    public void RestoreAll_LeavesAnUnpluggedMonitorsColoursForLater()
    {
        // The journal knows a monitor that was on DISPLAY1 last time; another monitor has that name now.
        GammaRamp unplugged = RampBuilder.Build(new ColorSettings(Gamma: 0.9));
        var journal = new RestoreJournalData();
        journal.Monitors[UnpluggedKey] = new RestoreEntry { DeviceName = Display1, Ramp = unplugged.ToBase64(), VibranceLevel = 40 };
        JsonFiles.WriteJournal(JournalPath, journal);
        _backend.Vibrance = new FakeVibrance { Level = 12 };
        _applier.Start();
        Apply(Warm);
        WaitFor(() => _backend.SetCalls == 1);

        Assert.True(_applier.RestoreAll(Wait));

        Assert.True(GammaRamp.Identity().ApproximatelyEquals(_backend.Ramps[Display1], 0));
        Assert.Equal(12, _backend.Vibrance.Level);
        RestoreJournalData? left = JsonFiles.ReadJournal(JournalPath);
        Assert.NotNull(left);
        Assert.Equal([UnpluggedKey], left.Monitors.Keys);
    }

    [Theory]
    [InlineData("""{"monitors":{"\\\\?\\display#test":null}}""")]
    [InlineData("""{"monitors":null}""")]
    public void Start_WithADamagedJournal_StillAppliesAndRestores(string json)
    {
        File.WriteAllText(JournalPath, json);
        _backend.Ramps[Display1] = Calibrated();
        _applier.Start();

        Apply(Warm);
        WaitFor(() => _backend.SetCalls == 1);
        Assert.True(RampBuilder.Build(Warm).ApproximatelyEquals(_backend.Ramps[Display1], 0));

        Assert.True(_applier.RestoreAll(Wait));
        Assert.True(Calibrated().ApproximatelyEquals(_backend.Ramps[Display1], 0));
    }

    [Fact]
    public void RestoreAll_FitsAnOriginalThatWindowsWouldRefuse()
    {
        // Captured while the wider range was on, and damaged since: too far from plain, and one step falls.
        GammaRamp refused = RampBuilder.Build(new ColorSettings(TemperatureK: 1900));
        refused.Green[100] = (ushort)(refused.Green[99] - 1);
        Assert.False(RampLimits.Default.Accepts(refused));
        var journal = new RestoreJournalData();
        journal.Monitors[FakeBackend.MonitorKey] = new RestoreEntry { DeviceName = Display1, Ramp = refused.ToBase64() };
        JsonFiles.WriteJournal(JournalPath, journal);
        _applier.Start();
        Apply(Warm);
        WaitFor(() => _backend.SetCalls == 1);

        Assert.True(_applier.RestoreAll(Wait));

        Assert.True(RampLimits.Default.Accepts(_backend.Ramps[Display1]));
    }

    [Theory]
    [InlineData("dimmed")]
    [InlineData("flat")]
    [InlineData("inverted")]
    [InlineData("no blue")]
    public void Apply_OverABrokenOrDimmedRamp_JournalsPlainColours(string start)
    {
        GammaRamp ramp = GammaRamp.Identity();
        switch (start)
        {
            case "dimmed":
                ramp = ramp.Scaled(0.6);
                break;
            case "flat":
                for (int c = 0; c < 3; c++)
                    ramp.Channel(c).Fill(0x8000);
                break;
            case "inverted":
                for (int c = 0; c < 3; c++)
                    ramp.Channel(c).Reverse();
                break;
            default:
                ramp.Blue.Clear();
                break;
        }
        _backend.Ramps[Display1] = ramp;
        _applier.Start();

        Apply(Warm);
        WaitFor(() => _backend.SetCalls == 1);
        RestoreJournalData? journal = JsonFiles.ReadJournal(JournalPath);
        Assert.True(GammaRamp.Identity().ApproximatelyEquals(GammaRamp.FromBase64(journal!.Monitors[FakeBackend.MonitorKey].Ramp)!, 0));

        Assert.True(_applier.RestoreAll(Wait));
        Assert.True(GammaRamp.Identity().ApproximatelyEquals(_backend.Ramps[Display1], 0));
    }

    [Fact]
    public void Start_WithJournalFromCrashedSession_RestoresThoseOriginals()
    {
        var journal = new RestoreJournalData();
        journal.Monitors[FakeBackend.MonitorKey] = new RestoreEntry { DeviceName = "\\\\.\\DISPLAY1", Ramp = Calibrated().ToBase64() };
        JsonFiles.WriteJournal(JournalPath, journal);
        _backend.Ramps["\\\\.\\DISPLAY1"] = RampBuilder.Build(new ColorSettings(TemperatureK: 3000)); // tint left behind
        _applier.Start();

        Apply(Warm);
        WaitFor(() => _backend.SetCalls > 0);
        _applier.RestoreAll(Wait);

        Assert.True(Calibrated().ApproximatelyEquals(_backend.Ramps["\\\\.\\DISPLAY1"], 0));
    }

    [Fact]
    public void Apply_SameSettingsTwice_SetsRampOnce()
    {
        _applier.Start();
        Apply(Warm);
        WaitFor(() => _backend.SetCalls == 1);

        Apply(Warm);
        _applier.RestoreAll(Wait); // barrier: the colour thread has processed everything before this

        Assert.Equal(2, _backend.SetCalls); // the warm ramp once, then the restore
    }

    [Fact]
    public void Apply_RampOutsideWindowsLimits_IsFittedAndReportedAsLimited()
    {
        _applier.Start();

        Apply(new ColorSettings(TemperatureK: 2000));
        WaitFor(() => _applier.Monitors.Count == 1 && _applier.Monitors[0].State != MonitorColorState.Original);

        Assert.Equal(MonitorColorState.Limited, _applier.Monitors[0].State);
        Assert.True(RampLimits.Default.Accepts(_backend.Ramps["\\\\.\\DISPLAY1"]));
    }

    [Fact]
    public void Apply_RefusedUnderTheWiderLimits_FallsBackToTheUsualOnes()
    {
        _backend.Limits = RampLimits.Extended; // "Allow stronger changes", but Windows still holds the usual limits
        _applier.Start();

        Apply(new ColorSettings(TemperatureK: 2000));
        WaitFor(() => _applier.Monitors.Count == 1 && _applier.Monitors[0].State != MonitorColorState.Original);

        Assert.Equal(MonitorColorState.Limited, _applier.Monitors[0].State);
        Assert.True(RampLimits.Default.Accepts(_backend.Ramps["\\\\.\\DISPLAY1"]));
    }

    [Fact]
    public void Apply_QuietlyIgnoredUnderTheWiderLimits_FallsBackToTheUsualOnes()
    {
        _backend.Limits = RampLimits.Extended;
        _backend.KeepsOldRamp = true;
        _applier.Start();

        Apply(new ColorSettings(TemperatureK: 2000));
        WaitFor(() => _applier.Monitors.Count == 1 && _applier.Monitors[0].State != MonitorColorState.Original);

        Assert.Equal(MonitorColorState.Limited, _applier.Monitors[0].State);
        GammaRamp milder = RampBuilder.FitToLimits(RampBuilder.Build(new ColorSettings(TemperatureK: 2000)), RampLimits.Default);
        Assert.True(milder.ApproximatelyEquals(_backend.Ramps[Display1], 0));
    }

    [Fact]
    public void OriginalColours_AreLeftToOtherPrograms()
    {
        _applier.Start();
        Apply(Warm);
        WaitFor(() => _backend.SetCalls == 1);
        _applier.Apply(MonitorTargets.None);
        WaitFor(() => _backend.SetCalls == 2);

        // DispHub is off; f.lux or a calibration loader sets its own colours.
        GammaRamp theirs = RampBuilder.Build(new ColorSettings(TemperatureK: 5000));
        _backend.SetFromOutside(theirs);
#pragma warning disable S2925 // Verifies no reapply occurs over the quick-check window.
        Thread.Sleep(2500); // past both quick checks after the change
#pragma warning restore S2925

        Assert.Equal(2, _backend.SetCalls);
        Assert.True(theirs.ApproximatelyEquals(_backend.Ramps["\\\\.\\DISPLAY1"], 0));
    }

    [Fact]
    public void WhileOff_AResumeOrDisplayChangeLeavesOtherProgramsColoursAlone()
    {
        _backend.Ramps[Display1] = Calibrated();
        _backend.Vibrance = new FakeVibrance { Level = 12 };
        _applier.Start();
        Apply(new ColorSettings(TemperatureK: 4000, Vibrance: 100));
        WaitFor(() => _backend.SetCalls == 1 && _backend.Vibrance.Level == 63);
        _applier.Apply(MonitorTargets.None);
        WaitFor(() => _backend.SetCalls == 2 && _backend.Vibrance.Level == 12);
        Assert.False(File.Exists(JournalPath));

        // DispHub is off; f.lux and the graphics driver's panel set their own colours, then the PC sleeps or a
        // monitor is plugged in.
        GammaRamp theirs = RampBuilder.Build(new ColorSettings(TemperatureK: 5000));
        _backend.SetFromOutside(theirs);
        _backend.Vibrance.Level = 30;
        _applier.Reapply();
        _applier.RefreshDisplays();

        Assert.False(SpinWait.SpinUntil(() => _backend.SetCalls > 2 || _backend.Vibrance.Level != 30, TimeSpan.FromMilliseconds(300)));
        Assert.True(_applier.RestoreAll(Wait));
        Assert.True(theirs.ApproximatelyEquals(_backend.Ramps[Display1], 0));
        Assert.Equal(30, _backend.Vibrance.Level);
    }

    [Fact]
    public void HdrComingOn_PutsTheOriginalBack()
    {
        _backend.Ramps[Display1] = Calibrated();
        _applier.Start();
        Apply(Warm);
        WaitFor(() => _backend.SetCalls == 1);

        _backend.Hdr = true;
        _applier.RefreshDisplays();
        WaitFor(() => _applier.Monitors[0].State == MonitorColorState.Hdr);

        Assert.Equal(2, _backend.SetCalls);
        Assert.True(Calibrated().ApproximatelyEquals(_backend.Ramps[Display1], 0));
    }

    [Fact]
    public void Targets_WithTheSameColours_AreTheSame()
    {
        var a = new MonitorTargets(new Dictionary<string, ColorSettings?> { ["x"] = Warm }, null);
        var b = new MonitorTargets(new Dictionary<string, ColorSettings?> { ["x"] = new ColorSettings(TemperatureK: 4000) }, null);
        var c = new MonitorTargets(new Dictionary<string, ColorSettings?> { ["x"] = null }, null);

        Assert.True(a.SameAs(b));
        Assert.False(a.SameAs(c));
        Assert.False(a.SameAs(MonitorTargets.None));
        Assert.True(MonitorTargets.None.SameAs(new MonitorTargets(new Dictionary<string, ColorSettings?>(), null)));
    }

    [Fact]
    public void Apply_HdrMonitor_LeavesGammaAlone()
    {
        _backend.Hdr = true;
        _applier.Start();

        Apply(Warm);
        WaitFor(() => _applier.Monitors.Count == 1 && _applier.Monitors[0].State == MonitorColorState.Hdr);

        Assert.Equal(0, _backend.SetCalls);
    }

    [Fact]
    public void Vibrance_OriginalLevelIsRestored()
    {
        _backend.Vibrance = new FakeVibrance { Level = 12 };
        _applier.Start();

        Apply(new ColorSettings(Vibrance: 100));
        WaitFor(() => _backend.Vibrance.Level == 63);
        _applier.RestoreAll(Wait);

        Assert.Equal(12, _backend.Vibrance.Level);
    }

    [Fact]
    public void Apply_RampResetJustAfter_IsPutBackQuickly()
    {
        _applier.Start();
        Apply(Warm);
        WaitFor(() => _backend.SetCalls == 1);

        // A game starting up puts the plain ramp back.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _backend.SetFromOutside(GammaRamp.Identity());
        WaitFor(() => _backend.SetCalls == 2);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}");
        Assert.True(RampBuilder.Build(Warm).ApproximatelyEquals(_backend.Ramps["\\\\.\\DISPLAY1"], 0));
    }

    [Fact]
    public void IdleDimming_IsLeftAlone_AndTheProfileComesBackAtOnceOnInput()
    {
        long idleMs = 0;
        using var applier = new ColorApplier(
            _backend, Path.Combine(_dir.Path, "idle.json"), NullLogger<ColorApplier>.Instance, idleTime: () => TimeSpan.FromMilliseconds(Interlocked.Read(ref idleMs)));
        applier.Start();
        applier.Apply(new MonitorTargets(new Dictionary<string, ColorSettings?>(), Warm));
        WaitFor(() => _backend.SetCalls == 1);

        // Minutes without input: the laptop dims by writing a plain ramp at 60 % (and again every second).
        Interlocked.Exchange(ref idleMs, 200_000);
        _backend.SetFromOutside(GammaRamp.Identity().Scaled(0.6));
#pragma warning disable S2925 // Verifies no reapply occurs while idle-dimmed.
        Thread.Sleep(1500);
#pragma warning restore S2925
        Assert.Equal(1, _backend.SetCalls); // no fight, no flicker

        // The mouse moves: the profile is back straight away, and again right after the laptop's own undim.
        Interlocked.Exchange(ref idleMs, 0);
        WaitFor(() => _backend.SetCalls == 2);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _backend.SetFromOutside(GammaRamp.Identity());
        WaitFor(() => _backend.SetCalls == 3);
        Assert.True(clock.Elapsed < TimeSpan.FromMilliseconds(300), $"took {clock.Elapsed}");
        Assert.True(RampBuilder.Build(Warm).ApproximatelyEquals(_backend.Ramps["\\\\.\\DISPLAY1"], 0));
    }

    [Fact]
    public void DimFactor_RecognisesAPlainDimmedRamp()
    {
        Assert.Equal(0.6, GammaRamp.Identity().Scaled(0.6).DimFactor()!.Value, 2);
        Assert.Null(GammaRamp.Identity().DimFactor()); // not dimmed
        Assert.Null(RampBuilder.Build(Warm).Scaled(0.6).DimFactor()); // coloured: not a plain dimmer
    }

    [Fact]
    public void Requests_AfterDispose_AreIgnored()
    {
        _applier.Start();
        _applier.Dispose();

        // A window closing during shut-down still asks for an update.
        Apply(Warm);
        _applier.RefreshDisplays();
        _applier.Reapply();
        Assert.True(_applier.RestoreAll(Wait));
    }

    [Fact]
    public void UntilNextCheck_SleepsOnlyWhenNoSettingsAreRequested()
    {
        Assert.Equal(Timeout.InfiniteTimeSpan, _applier.UntilNextCheck());

        _applier.Apply(new MonitorTargets(new Dictionary<string, ColorSettings?> { [FakeBackend.MonitorKey] = null }, null));
        Assert.Equal(Timeout.InfiniteTimeSpan, _applier.UntilNextCheck());

        _applier.Apply(new MonitorTargets(new Dictionary<string, ColorSettings?> { [FakeBackend.MonitorKey] = Warm }, null));
        Assert.NotEqual(Timeout.InfiniteTimeSpan, _applier.UntilNextCheck());

        Apply(Warm);
        Assert.NotEqual(Timeout.InfiniteTimeSpan, _applier.UntilNextCheck());
    }

    [Fact]
    public void UntilNextCheck_StaysAwakeWhenHdrMonitorHasAProfileApplied()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        int watchdogRuns = 0;
        _backend.Hdr = true;
        using var applier = new ColorApplier(
            _backend,
            Path.Combine(_dir.Path, "hdr-sleep.json"),
            NullLogger<ColorApplier>.Instance,
            clock,
            () =>
            {
                Interlocked.Increment(ref watchdogRuns);
                return TimeSpan.Zero;
            });
        applier.Start();

        applier.Apply(new MonitorTargets(new Dictionary<string, ColorSettings?>(), Warm));
        WaitFor(() => applier.Monitors.Count == 1 && applier.Monitors[0].State == MonitorColorState.Hdr);

        // Advance past the quick checks and wait for one watchdog pass to clear them, then stop the thread before inspecting.
        clock.Advance(TimeSpan.FromSeconds(10));
        WaitFor(() => Volatile.Read(ref watchdogRuns) > 0);
        applier.Dispose();

        Assert.Equal(TimeSpan.FromSeconds(5), applier.UntilNextCheck());
    }

    [Fact]
    public void UntilNextCheck_SleepsAfterProfileIsClearedAndQuickChecksFinish()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        int watchdogRuns = 0;
        using var applier = new ColorApplier(
            _backend,
            Path.Combine(_dir.Path, "clear-sleep.json"),
            NullLogger<ColorApplier>.Instance,
            clock,
            () =>
            {
                Interlocked.Increment(ref watchdogRuns);
                return TimeSpan.Zero;
            });
        applier.Start();

        applier.Apply(new MonitorTargets(new Dictionary<string, ColorSettings?>(), Warm));
        WaitFor(() => _backend.SetCalls == 1);
        applier.Apply(MonitorTargets.None);
        WaitFor(() => _backend.SetCalls == 2);

        int before = Volatile.Read(ref watchdogRuns);
        clock.Advance(TimeSpan.FromSeconds(10));
        WaitFor(() => Volatile.Read(ref watchdogRuns) > before);
        applier.Dispose();

        Assert.Equal(Timeout.InfiniteTimeSpan, applier.UntilNextCheck());
    }

    private void Apply(ColorSettings settings) =>
        _applier.Apply(new MonitorTargets(new Dictionary<string, ColorSettings?>(), settings));

    private static void WaitFor(Func<bool> condition) =>
        Assert.True(SpinWait.SpinUntil(condition, Wait), "timed out waiting for the colour thread");

    private static GammaRamp Calibrated() => RampBuilder.Build(new ColorSettings(Gamma: 1.05));

    private sealed class FakeBackend : IDisplayBackend
    {
        public const string MonitorKey = "\\\\?\\display#test";
        private int _setCalls;

        public Dictionary<string, GammaRamp> Ramps { get; } = new() { ["\\\\.\\DISPLAY1"] = GammaRamp.Identity() };
        public bool Hdr { get; set; }
        public int SetCalls => Volatile.Read(ref _setCalls);
        public FakeVibrance? Vibrance { get; set; }
        IVibranceProvider? IDisplayBackend.Vibrance => Vibrance;

        public void Initialize()
        {
        }

        public IReadOnlyList<MonitorInfo> GetMonitors() =>
            [new MonitorInfo(MonitorKey, "\\\\.\\DISPLAY1", "Test", true, false, Hdr, "TST0001")];

        public bool TryGetRamp(string deviceName, GammaRamp ramp)
        {
            lock (Ramps)
            {
                if (!Ramps.TryGetValue(deviceName, out GammaRamp? current))
                    return false;
                current.CopyTo(ramp);
                return true;
            }
        }

        /// <summary>Every set fails, as on a monitor that is asleep or mid mode change.</summary>
        public volatile bool FailSets;

        /// <summary>Outside the usual limits, report success but keep the old ramp, as some drivers do.</summary>
        public bool KeepsOldRamp { get; set; }

        /// <summary>Runs on the colour thread as each set begins, before anything changes.</summary>
        public Action? BeforeSet { get; set; }

        public GammaResult SetRamp(string deviceName, GammaRamp ramp)
        {
            BeforeSet?.Invoke();
            if (FailSets)
                return GammaResult.Failed;
            if (KeepsOldRamp && !RampLimits.Default.Accepts(ramp))
                return GammaResult.Rejected;
            lock (Ramps)
                Ramps[deviceName] = ramp.Clone();
            Interlocked.Increment(ref _setCalls);
            return RampLimits.Default.Accepts(ramp) ? GammaResult.Applied : GammaResult.Failed;
        }

        /// <summary>Another program changes the ramp.</summary>
        public void SetFromOutside(GammaRamp ramp)
        {
            lock (Ramps)
                Ramps["\\\\.\\DISPLAY1"] = ramp;
        }

        public RampLimits Limits { get; set; } = RampLimits.Default;

        public RampLimits GetRampLimits() => Limits;

        public void Dispose()
        {
        }
    }

    private sealed class FakeVibrance : IVibranceProvider
    {
        private int _level;

        public int Level
        {
            get => Volatile.Read(ref _level);
            set => Volatile.Write(ref _level, value);
        }

        public string Vendor => "Test";

        public void Refresh(IReadOnlyList<MonitorInfo> monitors)
        {
        }

        public VibranceRange? GetRange(string deviceName) => new VibranceRange(0, 63, 0);

        public int? GetLevel(string deviceName) => Level;

        public bool SetLevel(string deviceName, int level)
        {
            Level = level;
            return true;
        }

        public void Dispose()
        {
        }
    }
}
