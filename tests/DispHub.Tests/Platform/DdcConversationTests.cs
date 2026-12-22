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

        Assert.True(DdcConversation.Write(monitor, 30, 100, () => false));

        Assert.Equal(30, monitor.Level);
        Assert.Equal(1, monitor.Writes);
    }

    [Fact]
    public void Write_OnAStuckLine_GetsItGoingAndSetsTheLevel()
    {
        // Stuck: it says yes to the change and doesn't make it, and reads fail until enough come without a pause.
        var monitor = new FakeMonitor { Level = 100, StuckFor = 9 };

        Assert.True(DdcConversation.Write(monitor, 30, 100, () => false));

        Assert.Equal(30, monitor.Level);
        Assert.Equal(2, monitor.Writes);
    }

    [Fact]
    public void Read_OnAStuckLine_AsksUntilAnAnswerComes()
    {
        var monitor = new FakeMonitor { Level = 40, StuckFor = 9 };

        Assert.Equal(new HardwareLevel(40, 100), DdcConversation.Read(monitor));
    }

    [Fact]
    public void Read_WhereThereIsNoDdcCi_AsksOnce()
    {
        var monitor = new FakeMonitor { Unsupported = true };

        Assert.Null(DdcConversation.Read(monitor));

        Assert.Equal(1, monitor.Reads);
    }

    [Fact]
    public void Read_OfAMonitorThatNeverAnswers_GivesUp()
    {
        var monitor = new FakeMonitor { StuckFor = int.MaxValue };

        Assert.Null(DdcConversation.Read(monitor));

        Assert.InRange(monitor.Reads, 2, 20);
    }

    [Fact]
    public void Write_WithANewerLevelWaiting_IsNotReadBack()
    {
        var monitor = new FakeMonitor { Level = 100 };

        Assert.True(DdcConversation.Write(monitor, 30, 100, () => true));

        Assert.Equal(30, monitor.Level);
        Assert.Equal(0, monitor.Reads);
    }

    [Fact]
    public void Write_ThatTheMonitorKeepsIgnoring_SaysSo()
    {
        var monitor = new FakeMonitor { Level = 100, Locked = true };

        Assert.False(DdcConversation.Write(monitor, 30, 100, () => false));
    }

    [Fact]
    public void Write_ToAMonitorWithCoarseSteps_TakesTheNearestOne()
    {
        var monitor = new FakeMonitor { Level = 100, Step = 10 };

        Assert.True(DdcConversation.Write(monitor, 33, 100, () => false));

        Assert.Equal(30, monitor.Level);
    }

    [Fact]
    public void Write_ToAMonitorThatCannotBeRead_TakesItsWord()
    {
        var monitor = new FakeMonitor { Level = 100, Unsupported = true };

        Assert.True(DdcConversation.Write(monitor, 30, 100, () => false));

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

        Assert.True(DdcConversation.Write(monitor, percent, maximum, () => false));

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

        /// <summary>How many reads in a row, without a pause, it takes to get the line going.</summary>
        public int StuckFor { get; set; }
        public bool Locked { get; init; }
        public bool Unsupported { get; init; }

        public int Reads { get; private set; }
        public int Writes { get; private set; }
        private int _inARow;

        public HardwareLevel? Read(out bool never)
        {
            Reads++;
            never = Unsupported;
            _rest = 0;
            if (Unsupported || ++_inARow < StuckFor)
                return null;
            StuckFor = 0;
            return new HardwareLevel(Level, Maximum);
        }

        public bool Write(int value)
        {
            Writes++;
            if (_rest < NeededRest)
                return false;
            if (StuckFor == 0 && !Locked)
                Level = value / Step * Step;
            return true;
        }

        public void Pause(int milliseconds)
        {
            _rest += milliseconds;
            _inARow = 0;
        }
    }
}
