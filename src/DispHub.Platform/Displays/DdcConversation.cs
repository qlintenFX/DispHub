// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

namespace DispHub.Platform.Displays;

/// <summary>What kind of failure a DDC/CI call hit, so recovery knows whether to wait, resync or give up.</summary>
internal enum DdcError
{
    None,

    /// <summary>There is no DDC/CI here or the monitor has no brightness setting: asking again won't help.</summary>
    Unsupported,

    /// <summary>I2C transmit or receive failure (e.g. bus busy right after another command): a brief rest clears it.</summary>
    BusBusy,

    /// <summary>Framing or checksum mismatch: the monitor's DDC/CI state machine may be stuck.</summary>
    Desynced,

    /// <summary>The physical monitor handle is no longer valid (monitor disconnected or mode reset).</summary>
    Disconnected,

    /// <summary>Any other transient Win32 or driver error.</summary>
    Other,
}

internal readonly record struct DdcReadReply(HardwareLevel? Level, DdcError Error, int ErrorCode = 0);

internal readonly record struct DdcWriteOutcome(
    bool Succeeded,
    bool SkippedVerification = false,
    int? ActualPercent = null,
    int ErrorCode = 0);

/// <summary>One monitor's DDC/CI line, a message at a time. Exists so the conversation can be tested.</summary>
internal interface IDdcChannel
{
    /// <summary>Asks for the brightness (VCP 0x10).</summary>
    DdcReadReply Read();

    /// <summary>Sends a brightness. True only says that it was sent: monitors can take a change and ignore it.</summary>
    bool Write(int value, out DdcError error, out int errorCode);

    /// <summary>Sends a capabilities length query (0xF3) to flush a wedged monitor I2C state machine.</summary>
    void FlushCapabilities();

    /// <summary>Waits only as long as needed so at least <paramref name="milliseconds"/> have passed since the last DDC/CI call on this monitor.</summary>
    void Rest(int milliseconds);

    /// <summary>Unconditionally waits <paramref name="milliseconds"/>.</summary>
    void Pause(int milliseconds);
}

/// <summary>
/// How to talk to monitors that are picky about DDC/CI. Measured on an MSI G27CQ4: it rejects a command sent less
/// than ~30 ms after a read (0xC0262582), and checksum errors (0xC026258B) wedge its line into 0xC0262589 where reads
/// fail and writes falsely return OK while doing nothing. Resting between commands prevents collisions; rapid back-to-back
/// reads plus a capabilities-length flush (0xF3) unwedge a stuck line; reading back confirms the level arrived.
/// </summary>
internal static class DdcConversation
{
    /// <summary>The rest a monitor needs between normal DDC/CI commands (MCCS specifies 40–50 ms).</summary>
    internal const int PauseMilliseconds = 50;

    /// <summary>Settle time after flushing a wedged monitor with a capabilities-length query.</summary>
    internal const int FlushPauseMilliseconds = 200;

    /// <summary>Rapid reads attempted before escalating to a capabilities flush.</summary>
    internal const int RapidResyncReads = 6;

    private const int MaxReads = 20;
    private const int MaxReadMilliseconds = 2500;
    private const int MaxWrites = 4;

    /// <summary>
    /// Reads brightness, resting first after any recent command and recovering automatically if the monitor's I2C
    /// line is busy or wedged.
    /// </summary>
    public static HardwareLevel? Read(IDdcChannel channel) => Read(channel, out _, out _);

    public static HardwareLevel? Read(IDdcChannel channel, out bool unsupported, out int lastError)
    {
        unsupported = false;
        lastError = 0;

        channel.Rest(PauseMilliseconds);
        long start = Environment.TickCount64;
        int desyncStreak = 0;
        bool flushed = false;
        bool giveOneAfterFlush = false;

        for (int i = 0; i < MaxReads; i++)
        {
            if (i > 0 && !giveOneAfterFlush && Environment.TickCount64 - start >= MaxReadMilliseconds)
                break;
            giveOneAfterFlush = false;

            DdcReadReply reply = channel.Read();
            if (reply.Level is { } level)
                return level;

            lastError = reply.ErrorCode;
            if (reply.Error == DdcError.Unsupported)
            {
                unsupported = true;
                return null;
            }
            if (reply.Error == DdcError.Disconnected)
                return null;

            if (reply.Error == DdcError.Desynced)
            {
                desyncStreak++;
                if (!flushed && desyncStreak >= RapidResyncReads)
                {
                    channel.FlushCapabilities();
                    channel.Pause(FlushPauseMilliseconds);
                    flushed = true;
                    giveOneAfterFlush = true;
                }
                // Otherwise try again straight away with no pause: rapid reads clear 51-FF-FF stalls.
            }
            else
            {
                desyncStreak = 0;
                channel.Pause(PauseMilliseconds);
            }
        }
        return null;
    }

    /// <summary>
    /// Sets the brightness and reads it back, retrying if it didn't arrive. Skips read-back while
    /// <paramref name="newerWaiting"/> says another level is already queued (smooth slider drags), unless the line
    /// was already suspected wedged, in which case it resyncs first so drag steps aren't silently dropped.
    /// </summary>
    public static DdcWriteOutcome Write(
        IDdcChannel channel,
        int percent,
        int maximum,
        Func<bool> newerWaiting,
        ref bool needsResync)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        int value = (int)Math.Round(clamped * maximum / 100.0);

        if (needsResync && (Read(channel, out bool resyncUnsupported, out _) is not null || resyncUnsupported))
            needsResync = false;

        HardwareLevel? reached = null;
        int lastError = 0;

        for (int i = 0; i < MaxWrites; i++)
        {
            channel.Rest(PauseMilliseconds);
            bool sent = channel.Write(value, out DdcError writeError, out int writeErrorCode);
            if (!sent)
            {
                lastError = writeErrorCode;
                if (writeError is DdcError.Unsupported or DdcError.Disconnected)
                    return new DdcWriteOutcome(Succeeded: false, ErrorCode: writeErrorCode);
                needsResync = true;
                // Don't lie and claim success when the write failed, even if a newer value is waiting.
                if (newerWaiting())
                    return new DdcWriteOutcome(Succeeded: false, SkippedVerification: true, ErrorCode: writeErrorCode);
                channel.Pause(PauseMilliseconds);
                continue;
            }

            if (newerWaiting())
                return new DdcWriteOutcome(Succeeded: true, SkippedVerification: true);

            channel.Rest(PauseMilliseconds);
            HardwareLevel? level = Read(channel, out bool readUnsupported, out int readError);
            if (level is null)
            {
                if (readUnsupported)
                    return new DdcWriteOutcome(Succeeded: true); // Write-only monitor: its word has to do.
                lastError = readError;
                needsResync = true;
                continue;
            }

            needsResync = false;
            reached = level.Value;
            if (reached.Value.Current == value)
                return new DdcWriteOutcome(Succeeded: true, ActualPercent: clamped);
        }

        if (reached is { } actual)
        {
            // Some monitors only have coarse steps: accept the nearest step and report what the monitor actually took.
            bool closeEnough = Math.Abs(actual.Current - value) <= maximum / 20;
            return new DdcWriteOutcome(
                Succeeded: closeEnough,
                ActualPercent: actual.Percent,
                ErrorCode: closeEnough ? 0 : lastError);
        }

        needsResync = true;
        return new DdcWriteOutcome(Succeeded: false, ErrorCode: lastError);
    }
}
