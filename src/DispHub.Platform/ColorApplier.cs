// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Core.Color;
using DispHub.Core.Config;
using DispHub.Platform.Displays;
using DispHub.Platform.Gamma;
using Microsoft.Extensions.Logging;

namespace DispHub.Platform;

public enum MonitorColorState
{
    /// <summary>DispHub hasn't changed this monitor (or has restored it).</summary>
    Original,
    Applied,
    /// <summary>Windows refused the requested ramp; a milder version may be active.</summary>
    Limited,
    /// <summary>The monitor has no adjustable gamma ramp.</summary>
    Unsupported,
    /// <summary>HDR is on; Windows doesn't support gamma ramps in HDR, so only vibrance is applied.</summary>
    Hdr,
}

public sealed record MonitorStatus(MonitorInfo Monitor, MonitorColorState State, bool SupportsVibrance);

/// <summary>
/// Colours per monitor key; monitors not listed get <paramref name="Default"/>. Null settings mean
/// "restore the original colours".
/// </summary>
public sealed record MonitorTargets(IReadOnlyDictionary<string, ColorSettings?> PerMonitor, ColorSettings? Default)
{
    public static MonitorTargets None { get; } = new(new Dictionary<string, ColorSettings?>(), null);

    public ColorSettings? For(string monitorKey) =>
        PerMonitor.TryGetValue(monitorKey, out ColorSettings? settings) ? settings : Default;

    /// <summary>The same colours for every display (the record's own equality only compares the dictionaries).</summary>
    public bool SameAs(MonitorTargets other) =>
        Equals(Default, other.Default) &&
        PerMonitor.Count == other.PerMonitor.Count &&
        PerMonitor.All(p => other.PerMonitor.TryGetValue(p.Key, out ColorSettings? settings) && Equals(p.Value, settings));
}

public interface IColorApplier : IDisposable
{
    IReadOnlyList<MonitorStatus> Monitors { get; }

    /// <summary>Raised on the colour thread when the monitor list or a monitor's state changes.</summary>
    event EventHandler? StatusChanged;

    /// <summary>Raised on the colour thread when another program keeps resetting the display colours.</summary>
    event EventHandler? ExternalResetDetected;

    void Start();

    /// <summary>Requests these colours. Latest call wins.</summary>
    void Apply(MonitorTargets targets);

    /// <summary>Re-enumerates monitors and re-applies; call on display changes.</summary>
    void RefreshDisplays();

    /// <summary>Re-applies everything even if unchanged; call after resume or unlock.</summary>
    void Reapply();

    /// <summary>
    /// Restores every monitor DispHub touched and deletes the crash journal, for the exit: later requests are ignored.
    /// Blocks up to <paramref name="timeout"/>.
    /// </summary>
    bool RestoreAll(TimeSpan timeout);
}

/// <summary>
/// Applies colours on one dedicated thread. Gamma calls can take up to 200 ms, so requests are coalesced:
/// only the newest target is applied. Before the first change to a monitor its original ramp and vibrance
/// are written to restore.json, so a crash can be undone on the next start.
/// </summary>
public sealed class ColorApplier : IColorApplier
{
    private static readonly TimeSpan WatchdogInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan BackoffDuration = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Extra checks soon after a change: games and some graphics software reset the ramp just after they start or
    /// switch to full screen, which is exactly when an app profile was applied.
    /// </summary>
    private static readonly TimeSpan[] QuickChecks = [TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2)];

    /// <summary>
    /// Laptops with OLED screens (Lenovo's, for one) dim through the gamma ramp after a few minutes without input:
    /// they write a plain ramp turned down (again every second while dimmed), and the moment the mouse moves they
    /// write a plain full one. Both wipe the profile. Fighting the dim would flicker, so DispHub leaves it alone
    /// while nobody is at the PC, and puts the profile back the instant input comes back.
    /// </summary>
    private static readonly TimeSpan IdleForDimming = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan InputAgain = TimeSpan.FromSeconds(2);
    /// <summary>While idle: how often to look for input (cheap) and how often to read the ramps.</summary>
    private static readonly TimeSpan IdleInputInterval = TimeSpan.FromMilliseconds(30);

    private static readonly TimeSpan IdleRampInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>How long, after input comes back, the ramp is checked every <see cref="FastInterval"/>.</summary>
    private static readonly TimeSpan FastWindow = TimeSpan.FromSeconds(1.5);

    private static readonly TimeSpan FastInterval = TimeSpan.FromMilliseconds(15);
    private const int MaxResetsPerMinute = 3;

    private readonly IDisplayBackend _backend;
    private readonly string _journalPath;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly Func<TimeSpan> _idleTime;
    private readonly Lock _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;

    // Guarded by _gate.
    private MonitorTargets _requested = MonitorTargets.None;
    private bool _pendingApply;
    private bool _pendingNewTarget;
    private bool _pendingRefresh = true;
    private bool _pendingReapply;
    private TaskCompletionSource<bool>? _pendingRestore;
    private bool _stopping;

    // Colour thread only.
    /// <summary>The exit restore ran: nothing goes on screen again, not even a display change during the exit.</summary>
    private bool _restored;
    private RestoreJournalData _journal = new();
    private List<MonitorInfo> _monitors = [];
    private readonly Dictionary<string, GammaRamp> _appliedRamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly GammaRamp _readBack = new();
    private readonly Dictionary<string, int> _appliedVibrance = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MonitorColorState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<DateTimeOffset> _externalResets = new();
    private readonly List<DateTimeOffset> _quickChecks = [];
    private readonly HashSet<string> _vibranceFailures = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _watched = new(StringComparer.OrdinalIgnoreCase);
    private bool _wasIdle;
    private bool _dimmedByOther;
    private DateTimeOffset _fastUntil;
    private DateTimeOffset _lastRampCheck;
    private DateTimeOffset _lastVibranceProbe;
    private DateTimeOffset _backoffUntil;
    private RampLimits _limits = RampLimits.Default;

    private volatile IReadOnlyList<MonitorStatus> _status = [];

    /// <param name="idleTime">Time since the last user input; defaults to Windows' own.</param>
    public ColorApplier(
        IDisplayBackend backend,
        string journalPath,
        ILogger<ColorApplier> logger,
        TimeProvider? timeProvider = null,
        Func<TimeSpan>? idleTime = null)
    {
        _backend = backend;
        _journalPath = journalPath;
        _logger = logger;
        _time = timeProvider ?? TimeProvider.System;
        _idleTime = idleTime ?? Shell.WindowHelpers.IdleTime;
        _thread = new Thread(Run) { IsBackground = true, Name = "DispHub colour" };
    }

    public IReadOnlyList<MonitorStatus> Monitors => _status;

    public event EventHandler? StatusChanged;
    public event EventHandler? ExternalResetDetected;

    public void Start() => _thread.Start();

    public void Apply(MonitorTargets targets)
    {
        lock (_gate)
        {
            // The same colours again (a window switch, a fade step) mustn't end a pause from fighting another program.
            _pendingNewTarget |= !_requested.SameAs(targets);
            _requested = targets;
            _pendingApply = true;
        }
        Wake();
    }

    public void RefreshDisplays()
    {
        lock (_gate)
            _pendingRefresh = true;
        Wake();
    }

    public void Reapply()
    {
        lock (_gate)
            _pendingReapply = true;
        Wake();
    }

    public bool RestoreAll(TimeSpan timeout)
    {
        TaskCompletionSource<bool> done;
        lock (_gate)
        {
            if (!_thread.IsAlive || _stopping)
                return true;
            done = _pendingRestore ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        Wake();
        return done.Task.Wait(timeout) && done.Task.Result;
    }

    // Requests after Dispose are dropped: the thread has stopped and its event is gone (a window closing during
    // shut-down still asks for an update).
    private void Wake()
    {
        lock (_gate)
        {
            if (!_stopping)
                _wake.Set();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_stopping)
                return;
            _stopping = true;
        }
        _wake.Set();
        if (_thread.IsAlive)
            _thread.Join(TimeSpan.FromSeconds(3));
        // A thread still in a slow driver call keeps its handle and driver: freeing them under it would crash the exit.
        if (_thread.IsAlive)
            return;
        lock (_gate)
            _wake.Dispose();
        _backend.Dispose();
    }

    private void Run()
    {
        try
        {
            _backend.Initialize();
            _journal = JsonFiles.ReadJournal(_journalPath) ?? new RestoreJournalData();
            if (_journal.Monitors.Count > 0)
                _logger.LogWarning("Found colours from a previous session that didn't exit cleanly; they will be restored on exit.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Colour backend failed to initialise");
        }

        while (true)
        {
            _wake.WaitOne(UntilNextCheck());

            MonitorTargets requested;
            bool apply, newTarget, refresh, reapply, stopping;
            TaskCompletionSource<bool>? restore;
            lock (_gate)
            {
                (requested, apply, newTarget, refresh, reapply, restore, stopping) =
                    (_requested, _pendingApply, _pendingNewTarget, _pendingRefresh, _pendingReapply, _pendingRestore, _stopping);
                _pendingApply = _pendingNewTarget = _pendingRefresh = _pendingReapply = false;
                _pendingRestore = null;
            }

            try
            {
                if (restore is not null)
                {
                    restore.TrySetResult(RestoreOriginals());
                    _restored = true;
                }

                // Dispose's signal may have arrived with the restore's: stop now rather than wait for another.
                if (stopping)
                    return;
                if (_restored)
                    continue;

                if (refresh)
                    RefreshMonitors();

                if (apply || refresh || reapply)
                {
                    if (newTarget)
                        OnNewTarget();
                    ApplyAll(requested, force: refresh || reapply);
                }
                else
                {
                    RemovePastQuickChecks();
                    Watchdog(requested);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Colour update failed");
                restore?.TrySetResult(false);
            }
        }
    }

    /// <summary>A new profile or setting: fight resets again even if another program won earlier, and check soon.</summary>
    private void OnNewTarget()
    {
        _backoffUntil = default;
        _externalResets.Clear();
        ScheduleQuickChecks();
    }

    /// <summary>Without a lambda: this runs every 30 ms while nobody is at the PC, and shouldn't allocate.</summary>
    private void RemovePastQuickChecks()
    {
        DateTimeOffset now = _time.GetUtcNow();
        for (int i = _quickChecks.Count - 1; i >= 0; i--)
        {
            if (_quickChecks[i] <= now)
                _quickChecks.RemoveAt(i);
        }
    }

    private void ScheduleQuickChecks()
    {
        DateTimeOffset now = _time.GetUtcNow();
        _quickChecks.Clear();
        _quickChecks.AddRange(QuickChecks.Select(delay => now + delay));
    }

    internal TimeSpan UntilNextCheck()
    {
        if (_restored)
            return Timeout.InfiniteTimeSpan;
        DateTimeOffset now = _time.GetUtcNow();
        if (now < _fastUntil)
            return FastInterval;
        MonitorTargets requested;
        lock (_gate)
            requested = _requested;
        if (!HasSettings(requested) && _quickChecks.Count == 0)
            return Timeout.InfiniteTimeSpan;
        TimeSpan next = WatchdogInterval;
        // Only while a profile is on: nothing to protect otherwise, and the PC can sleep in peace.
        if (_watched.Count > 0 && (_wasIdle || _idleTime() >= IdleForDimming))
            next = IdleInputInterval;
        if (_quickChecks.Count > 0)
        {
            TimeSpan wait = _quickChecks.Min() - now;
            next = wait <= TimeSpan.Zero ? TimeSpan.Zero : wait < next ? wait : next;
        }
        return next;
    }

    private static bool HasSettings(MonitorTargets targets) =>
        targets.Default is not null || targets.PerMonitor.Values.Any(s => s is not null);

    private void RefreshMonitors()
    {
        _limits = _backend.GetRampLimits();
        _monitors = _backend.GetMonitors().ToList();
        _backend.Vibrance?.Refresh(_monitors);
        _appliedRamps.Clear();
        _appliedVibrance.Clear();
        _vibranceFailures.Clear();
        _watched.Clear();
        _logger.LogInformation("Monitors: {Monitors}", string.Join(", ", _monitors.Select(m => $"{m.Name} ({m.DeviceName})")));
    }

    private void ApplyAll(MonitorTargets requested, bool force)
    {
        if (force)
        {
            _appliedRamps.Clear();
            _appliedVibrance.Clear();
        }

        var seenDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (MonitorInfo monitor in _monitors)
        {
            // In clone mode several monitors share one GDI device; the first one decides.
            if (!seenDevices.Add(monitor.DeviceName))
                continue;

            ColorSettings? settings = requested.For(monitor.Key);
            ApplyGamma(monitor, settings);
            ApplyVibrance(monitor, settings);
        }
        PublishStatus();
    }

    private void ApplyGamma(MonitorInfo monitor, ColorSettings? settings)
    {
        RestoreEntry? original = _journal.Monitors.GetValueOrDefault(monitor.Key);

        if (monitor.IsHdr)
        {
            // Gamma ramps are undefined in HDR. Put back the original if we changed it before HDR was enabled.
            if (original?.Ramp is not null)
                PutOriginalRampBack(monitor, original);
            _watched.Remove(monitor.Key);
            _states[monitor.Key] = MonitorColorState.Hdr;
            return;
        }

        if (settings is null)
        {
            // A journaled ramp means ours may be on screen (also after a crash). Once the original is back, the colours
            // are the user's to change: f.lux, a game or a calibration loader may do so now, and DispHub forgets them.
            if (original?.Ramp is not null)
                PutOriginalRampBack(monitor, original);
            _watched.Remove(monitor.Key);
            _states[monitor.Key] = _states.GetValueOrDefault(monitor.Key) == MonitorColorState.Unsupported
                ? MonitorColorState.Unsupported
                : MonitorColorState.Original;
            return;
        }

        GammaRamp requestedRamp = RampBuilder.Build(settings);
        GammaRamp target = RampBuilder.FitToLimits(requestedRamp, _limits);
        if (_appliedRamps.TryGetValue(monitor.Key, out GammaRamp? applied) && applied.ApproximatelyEquals(target, 0))
            return;

        if (!EnsureOriginalCaptured(monitor))
        {
            _states[monitor.Key] = MonitorColorState.Unsupported;
            return;
        }

        GammaResult result = _backend.SetRamp(monitor.DeviceName, target);
        if (result != GammaResult.Applied && _limits != RampLimits.Default)
        {
            // Windows may still keep its usual limits (some drivers ignore the wider range, failing the call or quietly
            // keeping the old ramp): try a milder version.
            GammaRamp milder = RampBuilder.FitToLimits(requestedRamp, RampLimits.Default);
            GammaResult retried = _backend.SetRamp(monitor.DeviceName, milder);
            if (retried == GammaResult.Applied || (retried == GammaResult.Rejected && result == GammaResult.Failed))
            {
                target = milder;
                result = retried;
            }
        }
        _appliedRamps[monitor.Key] = target;
        if (result == GammaResult.Applied)
            _watched.Add(monitor.Key);
        else
            _watched.Remove(monitor.Key);
        _states[monitor.Key] = result switch
        {
            GammaResult.Applied when ReferenceEquals(target, requestedRamp) => MonitorColorState.Applied,
            GammaResult.Applied or GammaResult.Rejected => MonitorColorState.Limited,
            _ => MonitorColorState.Unsupported,
        };
    }

    private void ApplyVibrance(MonitorInfo monitor, ColorSettings? settings)
    {
        var vibrance = _backend.Vibrance;
        if (vibrance?.GetRange(monitor.DeviceName) is not { } range)
            return;

        RestoreEntry? original = _journal.Monitors.GetValueOrDefault(monitor.Key);
        if (settings is null)
        {
            if (original?.VibranceLevel is not { } originalLevel)
                return;
            if (vibrance.SetLevel(monitor.DeviceName, originalLevel))
            {
                _appliedVibrance.Remove(monitor.Key);
                ForgetOriginal(monitor.Key, ramp: false, vibrance: true);
            }
            else if (_vibranceFailures.Add(monitor.Key))
            {
                _logger.LogWarning("{Vendor} vibrance could not be put back on {Monitor}", vibrance.Vendor, monitor.Name);
            }
            return;
        }

        int level = VibranceMapping.ToDriverLevel(settings.Vibrance, range);

        if (_appliedVibrance.TryGetValue(monitor.Key, out int applied) && applied == level)
            return;

        if (original?.VibranceLevel is null)
        {
            int? current = vibrance.GetLevel(monitor.DeviceName);
            if (current is null)
                return;
            JournalEntry(monitor).VibranceLevel = current;
            SaveJournal();
        }

        if (vibrance.SetLevel(monitor.DeviceName, level))
        {
            _appliedVibrance[monitor.Key] = level;
            _vibranceFailures.Remove(monitor.Key);
        }
        else if (_vibranceFailures.Add(monitor.Key))
        {
            // Once per display until it works or the displays change, not on every slider step.
            _logger.LogWarning("{Vendor} vibrance could not be set on {Monitor}", vibrance.Vendor, monitor.Name);
        }
    }

    private bool EnsureOriginalCaptured(MonitorInfo monitor)
    {
        RestoreEntry entry = JournalEntry(monitor);
        if (entry.Ramp is not null)
            return true;

        var current = new GammaRamp();
        if (!_backend.TryGetRamp(monitor.DeviceName, current))
            return false;

        // A broken ramp (e.g. left flat or inverted by a crashed tool) is replaced by identity, and so is a laptop's
        // idle dimming that happened to be on: restoring that later would leave the screen dark.
        bool usable = RampLimits.Extended.Accepts(current) && Rises(current.Red) && Rises(current.Green) && Rises(current.Blue) &&
            current.DimFactor() is null;
        entry.Ramp = (usable ? current : GammaRamp.Identity()).ToBase64();
        SaveJournal();
        return true;
    }

    private RestoreEntry JournalEntry(MonitorInfo monitor)
    {
        if (!_journal.Monitors.TryGetValue(monitor.Key, out RestoreEntry? entry))
        {
            entry = new RestoreEntry { DeviceName = monitor.DeviceName };
            _journal.Monitors[monitor.Key] = entry;
        }
        return entry;
    }

    private static bool Rises(ReadOnlySpan<ushort> channel) => channel[^1] > channel[0];

    /// <summary>
    /// The journaled original, fitted to what Windows accepts now: it may have been captured under the wider range
    /// that is now off, or come from a damaged journal.
    /// </summary>
    private GammaRamp OriginalRamp(RestoreEntry original) =>
        RampBuilder.FitToLimits(GammaRamp.FromBase64(original.Ramp) ?? GammaRamp.Identity(), _limits);

    private void PutOriginalRampBack(MonitorInfo monitor, RestoreEntry original)
    {
        _appliedRamps.Remove(monitor.Key);
        if (_backend.SetRamp(monitor.DeviceName, OriginalRamp(original)) == GammaResult.Failed)
            _logger.LogWarning("Could not restore the original colours on {Display}", monitor.DeviceName);
        else
            ForgetOriginal(monitor.Key, ramp: true, vibrance: false);
    }

    /// <summary>The original is back on screen: DispHub no longer has anything there to undo.</summary>
    private void ForgetOriginal(string key, bool ramp, bool vibrance)
    {
        if (!_journal.Monitors.TryGetValue(key, out RestoreEntry? entry))
            return;
        if (ramp)
            entry.Ramp = null;
        if (vibrance)
            entry.VibranceLevel = null;
        if (entry.Ramp is null && entry.VibranceLevel is null)
            _journal.Monitors.Remove(key);
        if (_journal.Monitors.Count > 0)
            SaveJournal();
        else
            DeleteJournal();
    }

    /// <summary>
    /// Puts back every journaled original. What couldn't be put back stays in the journal, so the next start still
    /// knows the real colours: a monitor that failed (asleep, mid mode change) and one that isn't connected now.
    /// </summary>
    private bool RestoreOriginals()
    {
        // An exit straight after the start, before the colour thread looked for monitors.
        if (_monitors.Count == 0 && _journal.Monitors.Count > 0)
            RefreshMonitors();

        bool ok = true;
        var left = new RestoreJournalData();
        foreach ((string key, RestoreEntry entry) in _journal.Monitors)
        {
            MonitorInfo? monitor = _monitors.Find(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));
            if (monitor is null)
            {
                // Its old device name may belong to another monitor now: keep its colours for when it's back.
                left.Monitors[key] = entry;
                continue;
            }

            bool rampBack = entry.Ramp is null || monitor.IsHdr ||
                _backend.SetRamp(monitor.DeviceName, OriginalRamp(entry)) != GammaResult.Failed;
            if (!rampBack)
                _logger.LogWarning("Could not restore the original colours on {Display}", monitor.DeviceName);

            bool vibranceBack = entry.VibranceLevel is not { } level || _backend.Vibrance is not { } vibrance ||
                vibrance.SetLevel(monitor.DeviceName, level);
            if (!vibranceBack)
                _logger.LogWarning("Could not restore the original vibrance on {Display}", monitor.DeviceName);

            if (rampBack && vibranceBack)
            {
                _appliedRamps.Remove(key);
                _appliedVibrance.Remove(key);
                if (_states.GetValueOrDefault(key) is MonitorColorState.Applied or MonitorColorState.Limited)
                    _states[key] = MonitorColorState.Original;
                continue;
            }

            ok = false;
            left.Monitors[key] = new RestoreEntry
            {
                DeviceName = monitor.DeviceName,
                Ramp = rampBack ? null : entry.Ramp,
                VibranceLevel = vibranceBack ? null : entry.VibranceLevel,
            };
        }

        _journal = left;
        if (left.Monitors.Count > 0)
            SaveJournal();
        else
            DeleteJournal();

        PublishStatus();
        return ok;
    }

    /// <summary>Other programs, games and display events can reset the ramp. Put ours back, unless it keeps happening.</summary>
    private void Watchdog(MonitorTargets requested)
    {
        DateTimeOffset now = _time.GetUtcNow();
        TimeSpan idle = _idleTime();
        if (idle >= IdleForDimming)
        {
            _wasIdle = true;
        }
        else if (_wasIdle && idle < InputAgain)
        {
            // Back at the PC. A dimmer writes its own plain ramp right now: watch closely for a moment.
            _wasIdle = false;
            _fastUntil = now + FastWindow;
            if (ProbeVibranceAgain(now) && !_dimmedByOther)
                ApplyAll(requested, force: false);
            if (_dimmedByOther)
            {
                _dimmedByOther = false;
                ApplyAll(requested, force: true);
                return;
            }
        }

        // Dimmed by the laptop while nobody is here: leave it be until input comes back.
        if (_dimmedByOther)
            return;

        if (now < _backoffUntil || _watched.Count == 0)
            return;

        // While idle the loop wakes often to notice input; the ramps themselves are read less often.
        if (_wasIdle && now >= _fastUntil && now - _lastRampCheck < IdleRampInterval)
            return;
        _lastRampCheck = now;

        // The first monitor whose ramp isn't ours any more, read into _readBack.
        bool changed = false;
        foreach (MonitorInfo monitor in _monitors)
        {
            if (!_watched.Contains(monitor.Key) || !_appliedRamps.TryGetValue(monitor.Key, out GammaRamp? ramp))
                continue;
            if (_backend.TryGetRamp(monitor.DeviceName, _readBack) && !_readBack.ApproximatelyEquals(ramp, 512))
            {
                changed = true;
                break;
            }
        }

        if (!changed)
            return;

        if (idle >= IdleForDimming && _readBack.DimFactor() is not null)
        {
            _dimmedByOther = true;
            _logger.LogInformation("The screen was dimmed while idle (power saving); the profile comes back with the next input");
            return;
        }

        if (now < _fastUntil)
        {
            // The dimmer putting its own colours back as the user returns: not a fight, just put the profile back.
            ApplyAll(requested, force: true);
            return;
        }

        while (_externalResets.Count > 0 && now - _externalResets.Peek() > TimeSpan.FromMinutes(1))
            _externalResets.Dequeue();
        _externalResets.Enqueue(now);

        if (_externalResets.Count > MaxResetsPerMinute)
        {
            _backoffUntil = now + BackoffDuration;
            _externalResets.Clear();
            _logger.LogWarning("Another program keeps changing the display colours; pausing re-apply for {Minutes} minutes", BackoffDuration.TotalMinutes);
            ExternalResetDetected?.Invoke(this, EventArgs.Empty);
            return;
        }

        _logger.LogInformation("Display colours were reset externally; re-applying");
        ApplyAll(requested, force: true);
    }

    /// <summary>
    /// Graphics drivers can refuse to report vibrance while the laptop has dimmed the screen (Intel's does), so a
    /// display that started without it gets another look when someone is back, at most every ten minutes.
    /// </summary>
    private bool ProbeVibranceAgain(DateTimeOffset now)
    {
        if (_backend.Vibrance is not { } vibrance || now - _lastVibranceProbe < TimeSpan.FromMinutes(10))
            return false;
        if (_monitors.All(m => vibrance.GetRange(m.DeviceName) is not null))
            return false;
        _lastVibranceProbe = now;
        vibrance.Refresh(_monitors);
        _appliedVibrance.Clear();
        PublishStatus();
        return true;
    }

    private void SaveJournal()
    {
        try
        {
            JsonFiles.WriteJournal(_journalPath, _journal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not write the restore journal");
        }
    }

    private void DeleteJournal()
    {
        try
        {
            File.Delete(_journalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not delete the restore journal");
        }
    }

    private void PublishStatus()
    {
        bool vibrance(MonitorInfo m) => _backend.Vibrance?.GetRange(m.DeviceName) is not null;
        List<MonitorStatus> status = _monitors
            .Select(m => new MonitorStatus(m, _states.GetValueOrDefault(m.Key, MonitorColorState.Original), vibrance(m)))
            .ToList();
        if (status.SequenceEqual(_status))
            return;
        _status = status;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }
}
