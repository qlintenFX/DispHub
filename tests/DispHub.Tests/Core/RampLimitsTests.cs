// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Core.Color;

namespace DispHub.Tests.Core;

/// <summary>What Windows takes: a ramp that never falls, within 128 of 256 steps of identity unless widened.</summary>
public sealed class RampLimitsTests
{
    public static TheoryData<int> Channels => [0, 1, 2];

    [Theory]
    [MemberData(nameof(Channels))]
    public void ARampThatFalls_IsRefusedEvenWhenWidened(int channel)
    {
        GammaRamp ramp = GammaRamp.Identity();
        ramp.Channel(channel)[100] = (ushort)(ramp.Channel(channel)[99] - 1);

        Assert.False(RampLimits.Default.Accepts(ramp));
        Assert.False(RampLimits.Extended.Accepts(ramp));
    }

    [Theory]
    [MemberData(nameof(Channels))]
    public void AFlatStretch_IsAccepted(int channel)
    {
        GammaRamp ramp = GammaRamp.Identity();
        ramp.Channel(channel)[100] = ramp.Channel(channel)[99];

        Assert.True(RampLimits.Default.Accepts(ramp));
    }

    [Theory]
    [InlineData(0, 127, true)]
    [InlineData(0, 128, false)]
    [InlineData(0, -127, true)]
    [InlineData(0, -128, false)]
    [InlineData(1, 128, false)]
    [InlineData(2, -128, false)]
    public void ByDefault_EachEntryStaysWithin127StepsOfIdentity(int channel, int steps, bool accepted)
    {
        GammaRamp ramp = Shifted(channel, steps);

        Assert.Equal(accepted, RampLimits.Default.Accepts(ramp));
        Assert.True(RampLimits.Extended.Accepts(ramp));
    }

    /// <summary>Identity with one channel moved up or down by <paramref name="steps"/> of 256, held at the ends.</summary>
    private static GammaRamp Shifted(int channel, int steps)
    {
        GammaRamp ramp = GammaRamp.Identity();
        Span<ushort> values = ramp.Channel(channel);
        for (int i = 0; i < GammaRamp.Size; i++)
            values[i] = (ushort)(Math.Clamp(i + steps, 0, 255) * 257);
        return ramp;
    }
}
