// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Platform.Displays;

namespace DispHub.Tests.Platform;

public sealed class DdcConversationTests
{
    [Fact]
    public void Write_RestsBeforeTheChange_SoItIsNotRefusedAfterARead()
    {
        var monitor = new FakeMonitor { Level = 100 };
        Assert.Equal(100, DdcConversation.Read(monitor)!.Value.Current);

        bool needsResync = false;
        DdcWriteOutcome outcome = DdcConversation.Write(monitor, 30, 100, () => false, ref needsResync);

        Assert.True(outcome.Succeeded);
        Assert.False(outcome.SkippedVerification);
        Assert.Equal(30, outcome.ActualPercent);
        Assert.Equal(30, monitor.Level);
        Assert.Equal(1, monitor.Writes);
    }

    [Fact]
    public void Read_RestsAfterAPreviousRead_SoBackToBackCallsDoNotHitI2cError()
    {
        var monitor = new FakeMonitor { Level = 60, RejectImmediateRead = true };

        Assert.Equal(60, DdcConversation.Read(monitor)!.Value.Current);
        Assert.Equal(60, DdcConversation.Read(monitor)!.Value.Current);
        Assert.Equal(2, monitor.Reads);
    }

    [Fact]
    public void Read_RetriesWithPause_OnBusBusy()
    {
        var monitor = new FakeMonitor { Level = 45, BusyFor = 2 };

        Assert.Equal(new HardwareLevel(45, 100), DdcConversation.Read(monitor));
        Assert.Equal(3, monitor.Reads);
    }

    [Fact]
    public void Write_OnAStuckLine_GetsItGoingAndSetsTheLevel()
    {
        // Stuck: it says yes to the change and doesn't make it, and reads fail until enough come without a pause.
        var monitor = new FakeMonitor { Level = 100, StuckFor = 4 };
        bool needsResync = false;

        DdcWriteOutcome outcome = DdcConversation.Write(monitor, 30, 100, () => false, ref needsResync);

        Assert.True(outcome.Succeeded);
        Assert.False(needsResync);
        Assert.Equal(30, monitor.Level);
        Assert.Equal(2, monitor.Writes);
        Assert.Equal(0, monitor.Flushes);
    }

    [Fact]
    public void Read_OnADeeplyWedgedLine_EscalatesToCapabilitiesFlushAndRecovers()
    {
        // Deep wedge: plain GetVCP reads never clear it until a capabilities-length query (0xF3) flushes the line.
        var monitor = new FakeMonitor { Level = 16, DeeplyWedged = true };

        HardwareLevel? level = DdcConversation.Read(monitor, out bool unsupported, out _);

        Assert.Equal(new HardwareLevel(16, 100), level);
        Assert.False(unsupported);
        Assert.Equal(1, monitor.Flushes);
    }

    [Fact]
    public void Write_OnADeeplyWedgedLine_UnwedgesViaCapabilitiesFlushAndConfirmsLevel()
    {
        var monitor = new FakeMonitor { Level = 16, DeeplyWedged = true };
        bool needsResync = false;

        DdcWriteOutcome outcome = DdcConversation.Write(monitor, 85, 100, () => false, ref needsResync);

        Assert.True(outcome.Succeeded);
        Assert.Equal(85, outcome.ActualPercent);
        Assert.Equal(85, monitor.Level);
        Assert.Equal(1, monitor.Flushes);
        Assert.False(needsResync);
    }

    [Fact]
    public void Read_OnAStuckLine_AsksUntilAnAnswerComes()
    {
        var monitor = new FakeMonitor { Level = 40, StuckFor = 5 };

        Assert.Equal(new HardwareLevel(40, 100), DdcConversation.Read(monitor));
    }

    [Fact]
    public void Read_WhereThereIsNoDdcCi_AsksOnce()
    {
        var monitor = new FakeMonitor { Unsupported = true };

        Assert.Null(DdcConversation.Read(monitor, out bool unsupported, out _));

        Assert.True(unsupported);
        Assert.Equal(1, monitor.Reads);
    }

    [Fact]
    public void Read_WhenDisconnected_StopsAtOnceWithoutMarkingUnsupported()
    {
        var monitor = new FakeMonitor { Disconnected = true };

        Assert.Null(DdcConversation.Read(monitor, out bool unsupported, out _));

        Assert.False(unsupported);
        Assert.Equal(1, monitor.Reads);
    }

    [Fact]
    public void Read_OfAMonitorThatNeverAnswers_GivesUp()
    {
        var monitor = new FakeMonitor { StuckFor = int.MaxValue };

        Assert.Null(DdcConversation.Read(monitor, out bool unsupported, out _));

        Assert.False(unsupported);
        Assert.InRange(monitor.Reads, 2, 20);
        Assert.Equal(1, monitor.Flushes);
    }

    [Fact]
    public void Write_WithANewerLevelWaiting_IsNotReadBack_AndMarksVerificationSkipped()
    {
        var monitor = new FakeMonitor { Level = 100 };
        bool needsResync = false;

        DdcWriteOutcome outcome = DdcConversation.Write(monitor, 30, 100, () => true, ref needsResync);

        Assert.True(outcome.Succeeded);
        Assert.True(outcome.SkippedVerification);
        Assert.Equal(30, monitor.Level);
        Assert.Equal(0, monitor.Reads);
    }

    [Fact]
    public void Write_WithANewerLevelWaiting_DoesNotLieWhenSendFails()
    {
        var monitor = new FakeMonitor { Level = 100, FailWrites = true };
        bool needsResync = false;

        DdcWriteOutcome outcome = DdcConversation.Write(monitor, 30, 100, () => true, ref needsResync);

        Assert.False(outcome.Succeeded);
        Assert.True(needsResync);
        Assert.Equal(100, monitor.Level);
    }

    [Fact]
    public void Write_DuringADrag_WhenLineNeedsResync_UnwedgesFirstSoStepsLand()
    {
        var monitor = new FakeMonitor { Level = 40, StuckFor = 4 };
        bool needsResync = true;

        DdcWriteOutcome outcome = DdcConversation.Write(monitor, 65, 100, () => true, ref needsResync);

        Assert.True(outcome.Succeeded);
        Assert.False(needsResync);
        Assert.Equal(65, monitor.Level);
    }

    [Fact]
    public void Write_WhenReadBackFailsTransiently_DoesNotFalselyReportSuccess()
    {
        // A readable monitor whose line stays completely unreadable after writes must not silently report success.
        var monitor = new FakeMonitor { Level = 16, StuckFor = int.MaxValue };
        bool needsResync = false;

        DdcWriteOutcome outcome = DdcConversation.Write(monitor, 80, 100, () => false, ref needsResync);

        Assert.False(outcome.Succeeded);
        Assert.True(needsResync);
        Assert.Equal(16, monitor.Level);
    }

    [Fact]
    public void Write_ThatTheMonitorKeepsIgnoring_SaysSoAndReportsActualLevel()
    {
        var monitor = new FakeMonitor { Level = 100, Locked = true };
        bool needsResync = false;

        DdcWriteOutcome outcome = DdcConversation.Write(monitor, 30, 100, () => false, ref needsResync);

        Assert.False(outcome.Succeeded);
        Assert.Equal(100, outcome.ActualPercent);
    }

    [Fact]
    public void Write_ToAMonitorWithCoarseSteps_TakesTheNearestOneAndReportsActualPercent()
    {
        var monitor = new FakeMonitor { Level = 100, Step = 10 };
        bool needsResync = false;

        DdcWriteOutcome outcome = DdcConversation.Write(monitor, 33, 100, () => false, ref needsResync);

        Assert.True(outcome.Succeeded);
        Assert.Equal(30, outcome.ActualPercent);
        Assert.Equal(30, monitor.Level);
    }

    [Fact]
    public void Write_ToAMonitorThatCannotBeRead_TakesItsWord()
    {
        var monitor = new FakeMonitor { Level = 100, Unsupported = true };
        bool needsResync = false;

        DdcWriteOutcome outcome = DdcConversation.Write(monitor, 30, 100, () => false, ref needsResync);

        Assert.True(outcome.Succeeded);
        Assert.False(outcome.SkippedVerification);
        Assert.Equal(1, monitor.Writes);
    }

    [Theory]
    [InlineData(50, 255, 128)]
    [InlineData(100, 80, 80)]
    [InlineData(130, 100, 100)]
    [InlineData(-5, 100, 0)]
    public void Write_UsesTheMonitorsOwnScale(int percent, int maximum, int expected)
    {
        var monitor = new FakeMonitor { Level = 10, Maximum = maximum };
        bool needsResync = false;

        DdcWriteOutcome outcome = DdcConversation.Write(monitor, percent, maximum, () => false, ref needsResync);

        Assert.True(outcome.Succeeded);
        Assert.Equal(expected, monitor.Level);
    }

    /// <summary>Behaves as measured on an MSI G27CQ4: see <see cref="DdcConversation"/>.</summary>
    private sealed class FakeMonitor : IDdcChannel
    {
        private const int NeededRest = 30;
        private int _rest = NeededRest;

        public int Level { get; set; }
        public int Maximum { get; init; } = 100;
        public int Step { get; init; } = 1;

        /// <summary>How many rapid reads in a row, without a pause, it takes to get a lightly stuck line going.</summary>
        public int StuckFor { get; set; }

        /// <summary>Deep wedge: plain reads never clear it; only <see cref="FlushCapabilities"/> + pause clears it.</summary>
        public bool DeeplyWedged { get; set; }

        /// <summary>Transient bus-busy failures before reads succeed.</summary>
        public int BusyFor { get; set; }

        public bool RejectImmediateRead { get; init; }
        public bool FailWrites { get; init; }
        public bool Locked { get; init; }
        public bool Unsupported { get; init; }
        public bool Disconnected { get; init; }

        public int Reads { get; private set; }
        public int Writes { get; private set; }
        public int Flushes { get; private set; }
        private int _inARow;

        public DdcReadReply Read()
        {
            Reads++;
            if (Disconnected)
                return new DdcReadReply(null, DdcError.Disconnected, unchecked((int)0xC026258D));
            if (Unsupported)
                return new DdcReadReply(null, DdcError.Unsupported, unchecked((int)0xC0262584));
            if (RejectImmediateRead && _rest < NeededRest)
            {
                _rest = 0;
                return new DdcReadReply(null, DdcError.BusBusy, unchecked((int)0xC0262582));
            }
            _rest = 0;
            if (BusyFor > 0)
            {
                BusyFor--;
                return new DdcReadReply(null, DdcError.BusBusy, unchecked((int)0xC0262582));
            }
            if (DeeplyWedged)
                return new DdcReadReply(null, DdcError.Desynced, unchecked((int)0xC0262589));
            if (++_inARow < StuckFor)
                return new DdcReadReply(null, DdcError.Desynced, unchecked((int)0xC0262589));
            StuckFor = 0;
            return new DdcReadReply(new HardwareLevel(Level, Maximum), DdcError.None);
        }

        public bool Write(int value, out DdcError error, out int errorCode)
        {
            Writes++;
            if (Disconnected)
            {
                error = DdcError.Disconnected;
                errorCode = unchecked((int)0xC026258D);
                return false;
            }
            if (FailWrites || _rest < NeededRest)
            {
                _rest = 0;
                error = DdcError.BusBusy;
                errorCode = unchecked((int)0xC0262582);
                return false;
            }
            _rest = 0;
            if (StuckFor == 0 && !DeeplyWedged && !Locked)
                Level = value / Step * Step;
            error = DdcError.None;
            errorCode = 0;
            return true;
        }

        public void FlushCapabilities()
        {
            Flushes++;
            _rest = 0;
            _inARow = 0;
            DeeplyWedged = false;
        }

        public void Rest(int milliseconds)
        {
            if (_rest < milliseconds)
                Pause(milliseconds - _rest);
        }

        public void Pause(int milliseconds)
        {
            _rest += milliseconds;
            _inARow = 0;
        }
    }
}
