// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Core.Color;
using DispHub.Core.Licensing;

namespace DispHub.Tests.Core;

public sealed class FeatureGateTests
{
    [Fact]
    public void Trial_UnlocksEverythingPro()
    {
        var trial = new FeatureGate(IsPro: false, InTrial: true);
        Assert.True(trial.HasPro);
        Assert.True(trial.Schedules);
        Assert.True(trial.PerMonitorProfiles);
        Assert.Equal(FeatureGate.ProfileCeiling, trial.MaxProfiles);
        Assert.True(trial.CanAddAppRule(5));
    }

    [Fact]
    public void Free_KeepsThreeProfilesAndOneAppRule()
    {
        var free = new FeatureGate(IsPro: false);
        Assert.False(free.HasPro);
        Assert.True(free.CanUseProfile(2));
        Assert.False(free.CanUseProfile(3));
        Assert.True(free.CanAddAppRule(0));
        Assert.False(free.CanAddAppRule(1));
        Assert.True(free.CanUseAppRule(0));
        Assert.False(free.CanUseAppRule(1));
        Assert.False(free.Schedules);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void EveryProFeature_FollowsHasPro(bool isPro, bool inTrial, bool hasPro)
    {
        var gate = new FeatureGate(isPro, inTrial);

        Assert.Equal(hasPro, gate.HasPro);
        Assert.Equal(hasPro, gate.Schedules);
        Assert.Equal(hasPro, gate.PerMonitorProfiles);
        Assert.Equal(hasPro, gate.PanelOpacity);
        Assert.Equal(hasPro, gate.MonitorBrightnessInProfiles);
        Assert.Equal(hasPro, gate.DisplayModes);
        Assert.Equal(hasPro, gate.ShadowBoost);
        Assert.Equal(hasPro ? FeatureGate.ProfileCeiling : FeatureGate.FreeProfileLimit, gate.MaxProfiles);
        Assert.Equal(hasPro ? int.MaxValue : FeatureGate.FreeAppRuleLimit, gate.MaxAppRules);
        Assert.False(gate.CanUseProfile(-1));
        Assert.False(gate.CanUseAppRule(-1));
    }

    [Fact]
    public void Allowed_WithoutPro_TurnsOnlyShadowBoostOff()
    {
        var settings = new ColorSettings(Brightness: 10, Gamma: 1.2, Vibrance: 60, ShadowBoost: 40);

        Assert.Equal(settings with { ShadowBoost = 0 }, new FeatureGate(IsPro: false).Allowed(settings));
        Assert.Same(settings, new FeatureGate(IsPro: true).Allowed(settings));
        Assert.Same(settings, new FeatureGate(IsPro: false, InTrial: true).Allowed(settings));
    }

    [Fact]
    public void Pro_StopsAtTheCeiling()
    {
        var pro = new FeatureGate(IsPro: true);
        Assert.True(pro.CanAddProfile(FeatureGate.ProfileCeiling - 1));
        Assert.False(pro.CanAddProfile(FeatureGate.ProfileCeiling));
    }

    [Fact]
    public void TrialDaysLeft_CountsAPartDayAsOne()
    {
        var start = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
        DateTimeOffset end = FeatureGate.TrialEnds(start);
        Assert.Equal(start.AddDays(7), end);
        Assert.Equal(7, FeatureGate.TrialDaysLeft(end, start));
        Assert.Equal(1, FeatureGate.TrialDaysLeft(end, end.AddHours(-2)));
        Assert.Equal(0, FeatureGate.TrialDaysLeft(end, end));
        Assert.Equal(0, FeatureGate.TrialDaysLeft(end, end.AddDays(3)));
    }

    [Fact]
    public void FirstRun_IsTheEarliestKnown_AndNeverLaterThanNow()
    {
        var now = new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset week = now.AddDays(-7), month = now.AddDays(-30);

        Assert.Equal(now, FeatureGate.FirstRun(null, null, now)); // a new user
        Assert.Equal(week, FeatureGate.FirstRun(week, null, now));
        Assert.Equal(month, FeatureGate.FirstRun(null, month, now)); // reinstalled: the earlier install counts
        Assert.Equal(month, FeatureGate.FirstRun(week, month, now));
        Assert.Equal(month, FeatureGate.FirstRun(month, week, now));
        Assert.Equal(now, FeatureGate.FirstRun(now.AddDays(60), null, now)); // the clock was ahead at first run
    }
}
