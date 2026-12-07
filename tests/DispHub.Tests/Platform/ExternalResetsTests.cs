// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Platform;

namespace DispHub.Tests.Platform;

/// <summary>When DispHub stops putting its profile back over another program's colours.</summary>
public sealed class ExternalResetsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 20, 0, 0, TimeSpan.Zero);

    private readonly ExternalResets _resets = new();

    [Fact]
    public void ThreeResetsAMinute_AreEachPutBack()
    {
        for (int i = 0; i < ExternalResets.MaxPerMinute; i++)
            Assert.False(_resets.Count(Start.AddSeconds(i * 10)));

        Assert.False(_resets.IsPaused(Start.AddSeconds(30)));
    }

    [Fact]
    public void AFourthWithinAMinute_PausesForFiveMinutes()
    {
        for (int i = 0; i < ExternalResets.MaxPerMinute; i++)
            _resets.Count(Start.AddSeconds(i * 10));

        DateTimeOffset fourth = Start.AddSeconds(50);
        Assert.True(_resets.Count(fourth));

        Assert.True(_resets.IsPaused(fourth.AddMinutes(4.9)));
        Assert.False(_resets.IsPaused(fourth + ExternalResets.Pause));
    }

    [Fact]
    public void ResetsMoreThanAMinuteApart_NeverPause()
    {
        for (int i = 0; i < 20; i++)
            Assert.False(_resets.Count(Start.AddSeconds(i * 21)));
    }

    [Fact]
    public void AfterThePause_ItCountsAfresh()
    {
        for (int i = 0; i <= ExternalResets.MaxPerMinute; i++)
            _resets.Count(Start.AddSeconds(i));
        DateTimeOffset after = Start.AddMinutes(6);

        for (int i = 0; i < ExternalResets.MaxPerMinute; i++)
            Assert.False(_resets.Count(after.AddSeconds(i)));
    }

    [Fact]
    public void ANewProfile_EndsThePause()
    {
        for (int i = 0; i <= ExternalResets.MaxPerMinute; i++)
            _resets.Count(Start.AddSeconds(i));

        _resets.Clear();

        Assert.False(_resets.IsPaused(Start.AddSeconds(5)));
        Assert.False(_resets.Count(Start.AddSeconds(6)));
    }
}
