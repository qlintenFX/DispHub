// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Platform.Displays;
using Microsoft.Extensions.Logging;

namespace DispHub.Platform;

/// <summary>The brightness a profile wants on a screen, in percent, and which profile wants it.</summary>
public readonly record struct LevelTarget(Guid Profile, int Percent);

/// <summary>Screens' own brightness (a laptop's through Windows, monitors over DDC/CI), set on a thread of its own.</summary>
public interface IMonitorBrightness : IDisposable
{
    /// <summary>Monitors whose own brightness can be set, by monitor key, with the level last read or set (percent).</summary>
    IReadOnlyDictionary<string, int> Levels { get; }

    /// <summary>
    /// The levels monitors had before a profile changed them, by monitor key. Raised on the worker thread whenever
    /// it changes, so the controller can keep it in the settings and put them back after a crash.
    /// </summary>
    event EventHandler<IReadOnlyDictionary<string, int>>? OriginalsChanged;

    /// <summary>Raised on the worker thread when <see cref="Levels"/> changes.</summary>
    event EventHandler? Changed;

    /// <summary>
    /// Raised on the worker thread with the monitor key once its latest brightness write has finished (whether the
    /// screen took it or refused it) and no newer level is waiting, so sliders can settle straight away.
    /// </summary>
    event EventHandler<string>? WriteFinished;

    /// <summary>Starts the worker, knowing the levels to put back that an earlier session left changed.</summary>
    void Start(IReadOnlyDictionary<string, int> originals);

    /// <summary>Finds which of these screens answer.</summary>
    void Refresh(IReadOnlyList<MonitorInfo> monitors);

    /// <summary>
    /// What profiles want, by monitor key: a level, or null to put back the level from before. Latest call wins. A
    /// level is set once: a change by hand afterwards stays until another profile, or another level, is wanted.
    /// </summary>
    void Apply(IReadOnlyDictionary<string, LevelTarget?> targets, IReadOnlySet<string>? excluded = null);

    /// <summary>Sets a monitor's brightness by hand, as its own buttons would (the Displays page).</summary>
    void SetLevel(string monitorKey, int percent);

    /// <summary>
    /// Reads every screen's level again, for changes made outside DispHub that the screen can't report (a monitor's
    /// own buttons), and re-checks displays that failed transiently earlier.
    /// </summary>
    void Reread();

    /// <summary>Called after sleep or session unlock: re-probes displays that may have woken up and retries failed profile targets.</summary>
    void OnResumed() => Reread();

    /// <summary>
    /// Called when a display's refresh rate, resolution or HDR changed: once the display finishes re-syncing, checks
    /// that each non-excluded display kept the brightness DispHub set and restores it if it drifted.
    /// </summary>
    void OnDisplayModeChanged() => Reread();

    /// <summary>Puts back every level a profile changed, for the exit: later requests are ignored. Blocks up to <paramref name="timeout"/>.</summary>
    bool RestoreAll(TimeSpan timeout);
}

public sealed class MonitorBrightness : IMonitorBrightness
{
    private const int MaxProbeRetries = 2;
    private const int MaxApplyRetries = 2;
    private const int MaxModeRetries = 2;
    private static readonly TimeSpan DefaultProbeRetryDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DefaultApplyRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DefaultModeSettleDelay = TimeSpan.FromMilliseconds(2000);
    private static readonly TimeSpan DefaultModeConfirmDelay = TimeSpan.FromMilliseconds(1800);
    private static readonly long FailureLogCooldownMs = 2000;

    private readonly IHardwareBrightness _hardware;
    private readonly ILogger _logger;
    private readonly TimeSpan _probeRetryDelay;
    private readonly TimeSpan _applyRetryDelay;
    private readonly TimeSpan _modeSettleDelay;
    private readonly TimeSpan _modeConfirmDelay;
    private readonly Lock _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;

    // Guarded by _gate.
    private IReadOnlyList<MonitorInfo>? _pendingMonitors;
    private IReadOnlyDictionary<string, LevelTarget?>? _pendingTargets;
    private IReadOnlySet<string>? _pendingExcluded;
    private readonly Dictionary<string, int> _pendingManual = new(StringComparer.OrdinalIgnoreCase);
    private TaskCompletionSource<bool>? _pendingRestore;
    private bool _pendingReread;
    private bool _pendingResume;
    private bool _pendingModeChange;
    private bool _stopping;

    // Worker thread only.
    /// <summary>The exit restore ran: nothing is changed again, not even by a display change during the exit.</summary>
    private bool _restored;
    private List<MonitorInfo> _allMonitors = [];
    private readonly Dictionary<string, MonitorInfo> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _unsupported = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _excluded = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _levels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _originals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _desiredLevels = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, LevelTarget?> _targets = new Dictionary<string, LevelTarget?>();

    // What a profile last set per screen: set once, so a change by hand afterwards stays until the profile changes.
    // The profile counts, not only the level: two profiles at the same level each put theirs back.
    private readonly Dictionary<string, LevelTarget> _applied = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _applyRetriesLeft = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int ErrorCode, int? Actual, long At)> _lastFailureLog = new(StringComparer.OrdinalIgnoreCase);
    private long _nextProbeRetryAt;
    private int _probeRetriesLeft;
    private long _nextApplyRetryAt;
    private long _nextModeCheckAt;
    private bool _modeConfirmPending;
    private int _modeRetriesLeft;
    private IDisposable? _watch;

    private volatile IReadOnlyDictionary<string, int> _published = new Dictionary<string, int>();

    public MonitorBrightness(IHardwareBrightness hardware, ILogger<MonitorBrightness> logger)
        : this(hardware, logger, DefaultProbeRetryDelay, DefaultApplyRetryDelay, DefaultModeSettleDelay, DefaultModeConfirmDelay)
    {
    }

    internal MonitorBrightness(
        IHardwareBrightness hardware,
        ILogger<MonitorBrightness> logger,
        TimeSpan probeRetryDelay,
        TimeSpan applyRetryDelay,
        TimeSpan? modeSettleDelay = null,
        TimeSpan? modeConfirmDelay = null)
    {
        _hardware = hardware;
        _logger = logger;
        _probeRetryDelay = probeRetryDelay;
        _applyRetryDelay = applyRetryDelay;
        _modeSettleDelay = modeSettleDelay ?? DefaultModeSettleDelay;
        _modeConfirmDelay = modeConfirmDelay ?? DefaultModeConfirmDelay;
        _thread = new Thread(Run) { IsBackground = true, Name = "DispHub monitor brightness" };
    }

    public IReadOnlyDictionary<string, int> Levels => _published;

    public event EventHandler<IReadOnlyDictionary<string, int>>? OriginalsChanged;
    public event EventHandler? Changed;
    public event EventHandler<string>? WriteFinished;

    public void Start(IReadOnlyDictionary<string, int> originals)
    {
        ArgumentNullException.ThrowIfNull(originals);
        foreach ((string key, int level) in originals)
            _originals[key] = level;
        _thread.Start();
    }

    public void Refresh(IReadOnlyList<MonitorInfo> monitors)
    {
        lock (_gate)
            _pendingMonitors = monitors;
        Wake();
    }

    public void Apply(IReadOnlyDictionary<string, LevelTarget?> targets, IReadOnlySet<string>? excluded = null)
    {
        lock (_gate)
        {
            _pendingTargets = targets;
            if (excluded is not null)
                _pendingExcluded = excluded;
        }
        Wake();
    }

    public void SetLevel(string monitorKey, int percent)
    {
        lock (_gate)
            _pendingManual[monitorKey] = Math.Clamp(percent, 0, 100);
        Wake();
    }

    public void Reread()
    {
        lock (_gate)
            _pendingReread = true;
        Wake();
    }

    public void OnResumed()
    {
        lock (_gate)
            _pendingResume = true;
        Wake();
    }

    public void OnDisplayModeChanged()
    {
        lock (_gate)
            _pendingModeChange = true;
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
        _watch?.Dispose();
        // A thread still in a slow driver call keeps its handle: disposing it under the thread would crash the exit.
        if (!_thread.IsAlive)
        {
            lock (_gate)
                _wake.Dispose();
        }
    }

    private void Run()
    {
        while (true)
        {
            _wake.WaitOne(NextWaitMilliseconds());
            IReadOnlyList<MonitorInfo>? monitors;
            IReadOnlyDictionary<string, LevelTarget?>? targets;
            IReadOnlySet<string>? excluded;
            Dictionary<string, int> manual;
            TaskCompletionSource<bool>? restore;
            bool stopping, reread, resumed, modeChanged;
            lock (_gate)
            {
                (monitors, targets, excluded, restore, stopping, reread, resumed, modeChanged) =
                    (_pendingMonitors, _pendingTargets, _pendingExcluded, _pendingRestore, _stopping, _pendingReread, _pendingResume, _pendingModeChange);
                manual = new Dictionary<string, int>(_pendingManual, StringComparer.OrdinalIgnoreCase);
                _pendingMonitors = null;
                _pendingTargets = null;
                _pendingExcluded = null;
                _pendingRestore = null;
                _pendingReread = false;
                _pendingResume = false;
                _pendingModeChange = false;
                _pendingManual.Clear();
            }

            try
            {
                if (restore is not null)
                {
                    restore.TrySetResult(RestoreOriginals());
                    _restored = true;
                    _nextProbeRetryAt = 0;
                    _nextApplyRetryAt = 0;
                    _nextModeCheckAt = 0;
                    _modeConfirmPending = false;
                }
                // Dispose's signal may have arrived with the restore's: stop now rather than wait for another.
                if (stopping)
                    return;
                if (_restored)
                    continue;

                long now = Environment.TickCount64;
                if (modeChanged)
                {
                    // DisplayPort/HDMI links blank briefly during a refresh-rate or HDR switch, and some monitors
                    // reset brightness only after re-sync (~1.5–2+ s later): check once settled, then confirm once more.
                    _nextModeCheckAt = now + (long)_modeSettleDelay.TotalMilliseconds;
                    _modeConfirmPending = true;
                    _modeRetriesLeft = MaxModeRetries;
                }

                bool probeRetryDue = _nextProbeRetryAt != 0 && now >= _nextProbeRetryAt;
                bool applyRetryDue = _nextApplyRetryAt != 0 && now >= _nextApplyRetryAt;
                bool modeCheckDue = _nextModeCheckAt != 0 && now >= _nextModeCheckAt;
                if (probeRetryDue)
                    _nextProbeRetryAt = 0;
                if (applyRetryDue)
                    _nextApplyRetryAt = 0;
                if (modeCheckDue)
                    _nextModeCheckAt = 0;

                if (excluded is not null)
                    UpdateExcluded(excluded);

                bool changed = false;
                bool discoveredNew = false;
                var finishedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                if (monitors is not null)
                {
                    changed |= Probe(monitors);
                }
                else if (resumed)
                {
                    _probeRetriesLeft = MaxProbeRetries;
                    _applyRetriesLeft.Clear();
                    discoveredNew = ProbeMissing(includeUnsupported: true, consumeRetry: false);
                    changed |= discoveredNew;
                    changed |= ReadAgain(manual);
                }
                else
                {
                    if (probeRetryDue || modeCheckDue)
                    {
                        discoveredNew = ProbeMissing(includeUnsupported: false, consumeRetry: probeRetryDue);
                        changed |= discoveredNew;
                    }
                    if (reread)
                    {
                        discoveredNew |= ProbeMissing(includeUnsupported: false, consumeRetry: false);
                        changed |= discoveredNew;
                        changed |= ReadAgain(manual);
                    }
                }

                if (targets is not null)
                    UpdateTargets(targets);

                var verifiedThisTick = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (monitors is not null || targets is not null || discoveredNew || resumed || applyRetryDue || modeCheckDue)
                    changed |= ApplyTargets(manual, finishedKeys, verifiedThisTick);

                foreach ((string key, int percent) in manual)
                {
                    if (_excluded.Contains(key))
                        continue;
                    _desiredLevels[key] = percent;
                    (bool updated, bool settled) = Write(key, percent, always: false, target: null, pendingManualInBatch: null);
                    changed |= updated;
                    if (settled)
                        finishedKeys.Add(key);
                }

                if (modeCheckDue)
                    changed |= ReconcileAfterModeChange(manual, verifiedThisTick, finishedKeys);

                if (changed)
                    Publish();

                foreach (string key in finishedKeys.Where(k => !HasPendingWrite(k)))
                    WriteFinished?.Invoke(this, key);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Monitor brightness update failed");
                restore?.TrySetResult(false);
            }
        }
    }

    private int NextWaitMilliseconds()
    {
        if (_restored)
            return Timeout.Infinite;
        long earliest = 0;
        Consider(ref earliest, _nextProbeRetryAt);
        Consider(ref earliest, _nextApplyRetryAt);
        Consider(ref earliest, _nextModeCheckAt);
        if (earliest == 0)
            return Timeout.Infinite;
        long remaining = earliest - Environment.TickCount64;
        return remaining <= 0 ? 0 : (int)Math.Min(remaining, int.MaxValue);

        static void Consider(ref long earliest, long candidate)
        {
            if (candidate != 0 && (earliest == 0 || candidate < earliest))
                earliest = candidate;
        }
    }

    private void UpdateExcluded(IReadOnlySet<string> excluded)
    {
        _excluded.Clear();
        foreach (string key in excluded)
        {
            _excluded.Add(key);
            _desiredLevels.Remove(key);
        }
    }

    private bool Probe(IReadOnlyList<MonitorInfo> monitors)
    {
        _allMonitors = [.. monitors];
        _devices.Clear();
        _unsupported.Clear();
        _levels.Clear();
        _applyRetriesLeft.Clear();
        _nextProbeRetryAt = 0;
        _nextApplyRetryAt = 0;
        _probeRetriesLeft = MaxProbeRetries;

        bool anyTransientFailure = false;
        foreach (MonitorInfo monitor in monitors)
        {
            HardwareReadResult read = _hardware.ReadLevel(monitor);
            if (read.Level is { } level)
            {
                _devices[monitor.Key] = monitor;
                _levels[monitor.Key] = level.Percent;
            }
            else if (read.Unsupported)
            {
                _unsupported.Add(monitor.Key);
            }
            else
            {
                anyTransientFailure = true;
            }
        }
        if (_devices.Count > 0)
            _logger.LogInformation("Screen brightness: {Monitors}", string.Join(", ", monitors.Where(m => _devices.ContainsKey(m.Key)).Select(m => m.Name)));
        if (anyTransientFailure && _probeRetriesLeft > 0)
            _nextProbeRetryAt = Environment.TickCount64 + (long)_probeRetryDelay.TotalMilliseconds;

        // Screens may have come back with other levels: profiles set theirs again.
        _applied.Clear();
        EnsureWatching();
        return true;
    }

    private bool ProbeMissing(bool includeUnsupported, bool consumeRetry)
    {
        if (consumeRetry && _probeRetriesLeft > 0)
            _probeRetriesLeft--;

        bool discovered = false;
        bool anyTransientFailure = false;
        foreach (MonitorInfo monitor in _allMonitors.Where(m => !_devices.ContainsKey(m.Key) && (includeUnsupported || !_unsupported.Contains(m.Key))))
        {
            HardwareReadResult read = _hardware.ReadLevel(monitor);
            if (read.Level is { } level)
            {
                _unsupported.Remove(monitor.Key);
                _devices[monitor.Key] = monitor;
                _levels[monitor.Key] = level.Percent;
                discovered = true;
                _logger.LogInformation("Screen brightness answered later: {Monitor}", monitor.Name);
            }
            else if (read.Unsupported)
            {
                _unsupported.Add(monitor.Key);
            }
            else
            {
                anyTransientFailure = true;
            }
        }

        if (anyTransientFailure && _probeRetriesLeft > 0)
            _nextProbeRetryAt = Environment.TickCount64 + (long)_probeRetryDelay.TotalMilliseconds;
        else
            _nextProbeRetryAt = 0;

        if (discovered)
            EnsureWatching();
        return discovered;
    }

    private void EnsureWatching()
    {
        // A laptop screen reports its changes, from its keys or Windows' slider, so DispHub shows them as they happen.
        if (_watch is null && _devices.Values.Any(_hardware.ReportsChanges))
            _watch = _hardware.WatchChanges(Reread);
    }

    private bool ReadAgain(Dictionary<string, int> skipManual)
    {
        bool changed = false;
        foreach ((string key, MonitorInfo monitor) in _devices)
        {
            // Don't waste a DDC read on a monitor whose brightness we're about to overwrite in the same batch.
            if (skipManual.ContainsKey(key))
                continue;
            if (_hardware.ReadLevel(monitor).Level is { } level && _levels.GetValueOrDefault(key, -1) != level.Percent)
            {
                _levels[key] = level.Percent;
                // Changed outside DispHub (the monitor's buttons or laptop keys): respect it rather than fighting it.
                _desiredLevels.Remove(key);
                changed = true;
            }
        }
        return changed;
    }

    private void UpdateTargets(IReadOnlyDictionary<string, LevelTarget?> targets)
    {
        foreach ((string key, LevelTarget? wanted) in targets)
        {
            if (_targets.GetValueOrDefault(key) != wanted)
                _applyRetriesLeft.Remove(key);
        }
        _targets = targets;
    }

    private bool ApplyTargets(Dictionary<string, int> pendingManualInBatch, HashSet<string> finishedKeys, HashSet<string> verifiedThisTick)
    {
        bool changed = false;
        bool originalsChanged = false;
        bool scheduleRetry = false;
        foreach (string key in _devices.Keys)
        {
            LevelTarget? target = _excluded.Contains(key) ? null : _targets.GetValueOrDefault(key);
            if (target is { } wanted)
            {
                // The level from before the first change is what comes back afterwards.
                if (!_originals.ContainsKey(key) && _levels.TryGetValue(key, out int current))
                {
                    _originals[key] = current;
                    originalsChanged = true;
                }
                if (_applied.TryGetValue(key, out LevelTarget done) && done == wanted)
                    continue;
                _desiredLevels[key] = wanted.Percent;
                // Written even when the screen seems to be there already: what was last read may be out of date
                // (a monitor's own buttons), and a profile switch that does nothing looks broken.
                (bool updated, bool settled, bool succeeded, bool skippedVerification) =
                    WriteInternal(key, wanted.Percent, always: true, wanted, pendingManualInBatch);
                changed |= updated;
                if (settled)
                    finishedKeys.Add(key);
                if (succeeded)
                {
                    if (skippedVerification)
                    {
                        // An unverified drag step isn't confirmed: clear _applied so dragging back still writes.
                        _applied.Remove(key);
                    }
                    else
                    {
                        _applied[key] = wanted;
                        _applyRetriesLeft.Remove(key);
                        verifiedThisTick.Add(key);
                        if (_levels.TryGetValue(key, out int actual))
                            _desiredLevels[key] = actual;
                    }
                }
                else
                {
                    _applied.Remove(key);
                    scheduleRetry |= ConsumeApplyRetry(key, wanted.Percent, wanted, pendingManualInBatch);
                }
            }
            else
            {
                _applied.Remove(key);
                if (_originals.TryGetValue(key, out int original))
                {
                    if (!_excluded.Contains(key))
                        _desiredLevels[key] = original;
                    (bool updated, bool settled, bool succeeded, _) =
                        WriteInternal(key, original, always: true, target: null, pendingManualInBatch);
                    changed |= updated;
                    if (settled)
                        finishedKeys.Add(key);
                    if (succeeded)
                    {
                        _originals.Remove(key);
                        _applyRetriesLeft.Remove(key);
                        verifiedThisTick.Add(key);
                        originalsChanged = true;
                    }
                    else
                    {
                        // Keep the original until it actually lands (e.g. a concurrent refresh-rate switch blanked the screen).
                        scheduleRetry |= ConsumeApplyRetry(key, original, target: null, pendingManualInBatch);
                    }
                }
                else
                {
                    _applyRetriesLeft.Remove(key);
                }
            }
        }
        if (scheduleRetry)
            _nextApplyRetryAt = Environment.TickCount64 + (long)_applyRetryDelay.TotalMilliseconds;
        if (originalsChanged)
            OriginalsChanged?.Invoke(this, new Dictionary<string, int>(_originals, StringComparer.OrdinalIgnoreCase));
        return changed;
    }

    /// <summary>
    /// After a refresh-rate or HDR switch settles, checks that every non-excluded monitor still has the brightness
    /// DispHub set for it, and re-applies it if the monitor dropped or reset brightness during mode re-sync.
    /// </summary>
    private bool ReconcileAfterModeChange(
        Dictionary<string, int> pendingManualInBatch,
        HashSet<string> verifiedThisTick,
        HashSet<string> finishedKeys)
    {
        bool changed = false;
        bool needFollowUp = false;
        foreach ((string key, MonitorInfo monitor) in _devices)
        {
            if (_excluded.Contains(key) ||
                pendingManualInBatch.ContainsKey(key) ||
                verifiedThisTick.Contains(key) ||
                !_desiredLevels.TryGetValue(key, out int desired))
            {
                continue;
            }

            HardwareReadResult read = _hardware.ReadLevel(monitor);
            if (read.Level is { } actual && actual.Percent == desired)
            {
                if (_levels.GetValueOrDefault(key, -1) != actual.Percent)
                {
                    _levels[key] = actual.Percent;
                    changed = true;
                }
                continue;
            }

            (bool updated, bool settled, bool succeeded, _) =
                WriteInternal(key, desired, always: true, target: _targets.GetValueOrDefault(key), pendingManualInBatch);
            changed |= updated;
            if (settled)
                finishedKeys.Add(key);
            if (succeeded)
            {
                if (_levels.TryGetValue(key, out int landed))
                    _desiredLevels[key] = landed;
            }
            else if (!IsNewerWaiting(key, desired, _targets.GetValueOrDefault(key), pendingManualInBatch))
            {
                needFollowUp = true;
            }
        }

        if (needFollowUp && _modeRetriesLeft > 0)
        {
            _modeRetriesLeft--;
            _nextModeCheckAt = Environment.TickCount64 + (long)_applyRetryDelay.TotalMilliseconds;
        }
        else if (_modeConfirmPending)
        {
            _modeConfirmPending = false;
            if (_devices.Keys.Any(k => !_excluded.Contains(k) && _desiredLevels.ContainsKey(k)))
                _nextModeCheckAt = Environment.TickCount64 + (long)_modeConfirmDelay.TotalMilliseconds;
        }
        return changed;
    }

    private bool ConsumeApplyRetry(string key, int percent, LevelTarget? target, Dictionary<string, int>? pendingManualInBatch)
    {
        if (IsNewerWaiting(key, percent, target, pendingManualInBatch))
            return false;
        int left = _applyRetriesLeft.TryGetValue(key, out int remaining) ? remaining : MaxApplyRetries;
        if (left <= 0)
            return false;
        _applyRetriesLeft[key] = left - 1;
        return true;
    }

    private (bool Updated, bool Settled) Write(
        string key,
        int percent,
        bool always,
        LevelTarget? target,
        Dictionary<string, int>? pendingManualInBatch)
    {
        (bool updated, bool settled, _, _) = WriteInternal(key, percent, always, target, pendingManualInBatch);
        return (updated, settled);
    }

    /// <summary>
    /// Sets a screen's level; unless <paramref name="always"/>, only when it isn't known to be there already.
    /// <paramref name="target"/> is what a profile wanted, when it was one that did.
    /// </summary>
    private (bool Updated, bool Settled, bool Succeeded, bool SkippedVerification) WriteInternal(
        string key,
        int percent,
        bool always,
        LevelTarget? target,
        Dictionary<string, int>? pendingManualInBatch)
    {
        if (!_devices.TryGetValue(key, out MonitorInfo? device))
            return (false, false, false, false);
        if (!always && _levels.GetValueOrDefault(key, -1) == percent)
            return (false, true, true, false);

        HardwareWriteResult result = _hardware.WriteLevel(device, percent, () => IsNewerWaiting(key, percent, target, pendingManualInBatch));
        if (!result.Succeeded)
        {
            LogFailure(key, device.DeviceName, percent, result);
            bool updated = false;
            if (result.ActualPercent is { } actual && _levels.GetValueOrDefault(key, -1) != actual)
            {
                _levels[key] = actual;
                updated = true;
            }
            return (updated, !result.SkippedVerification, false, result.SkippedVerification);
        }

        _lastFailureLog.Remove(key);
        int reported = result.ActualPercent ?? percent;
        bool levelChanged = _levels.GetValueOrDefault(key, -1) != reported;
        _levels[key] = reported;
        return (levelChanged, !result.SkippedVerification, true, result.SkippedVerification);
    }

    private void LogFailure(string key, string deviceName, int targetPercent, HardwareWriteResult result)
    {
        long now = Environment.TickCount64;
        if (_lastFailureLog.TryGetValue(key, out (int ErrorCode, int? Actual, long At) last) &&
            last.ErrorCode == result.ErrorCode &&
            last.Actual == result.ActualPercent &&
            now - last.At < FailureLogCooldownMs)
        {
            return;
        }
        _lastFailureLog[key] = (result.ErrorCode, result.ActualPercent, now);

        if (result.ActualPercent is { } actual && result.ErrorCode != 0)
            _logger.LogWarning("Could not set the brightness of {Device} to {Target}% (monitor stayed at {Actual}%, error 0x{Error:X8})", deviceName, targetPercent, actual, result.ErrorCode);
        else if (result.ActualPercent is { } actualOnly)
            _logger.LogWarning("Could not set the brightness of {Device} to {Target}% (monitor stayed at {Actual}%)", deviceName, targetPercent, actualOnly);
        else if (result.ErrorCode != 0)
            _logger.LogWarning("Could not set the brightness of {Device} to {Target}% (error 0x{Error:X8})", deviceName, targetPercent, result.ErrorCode);
        else
            _logger.LogWarning("Could not set the brightness of {Device} to {Target}%", deviceName, targetPercent);
    }

    /// <summary>
    /// Whether another level is certain to be written to the screen after this one. The same level asked for again
    /// doesn't count, as that isn't written twice.
    /// </summary>
    private bool IsNewerWaiting(string key, int percent, LevelTarget? target, Dictionary<string, int>? pendingManualInBatch)
    {
        if (pendingManualInBatch is not null && pendingManualInBatch.TryGetValue(key, out int batchManual) && batchManual != percent)
            return true;
        lock (_gate)
        {
            return (_pendingManual.TryGetValue(key, out int manual) && manual != percent) ||
                (target is not null && _pendingTargets is { } targets && targets.GetValueOrDefault(key) != target);
        }
    }

    private bool HasPendingWrite(string key)
    {
        lock (_gate)
        {
            if (_pendingManual.ContainsKey(key))
                return true;
            if (_pendingTargets is { } targets && targets.TryGetValue(key, out LevelTarget? wanted))
            {
                return wanted is { } target
                    ? !_applied.TryGetValue(key, out LevelTarget done) || done != target
                    : _originals.ContainsKey(key);
            }
            return false;
        }
    }

    private bool RestoreOriginals()
    {
        bool ok = true;
        foreach ((string key, int original) in _originals)
        {
            if (_devices.ContainsKey(key) && _levels.GetValueOrDefault(key, -1) != original)
            {
                (_, _, bool succeeded, _) = WriteInternal(key, original, always: true, target: null, pendingManualInBatch: null);
                if (!succeeded)
                    ok = false;
            }
        }
        _applied.Clear();
        _desiredLevels.Clear();
        if (_originals.Count > 0)
        {
            _originals.Clear();
            OriginalsChanged?.Invoke(this, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
        }
        Publish();
        return ok;
    }

    private void Publish()
    {
        _published = new Dictionary<string, int>(_levels, StringComparer.OrdinalIgnoreCase);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
