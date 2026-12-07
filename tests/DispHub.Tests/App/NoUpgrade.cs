// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Services;

namespace DispHub.Tests.App;

/// <summary>An upgrade service that shows nothing, for view models that only need one.</summary>
internal sealed class NoUpgrade : IUpgradeService
{
    /// <summary>How often the Pro offer would have been shown.</summary>
    public int Offers { get; private set; }

    public void ShowUpgrade(string feature) => Offers++;

    public Task PurchaseAsync() => Task.CompletedTask;

    public Task ShowTrialEndedAsync(int appSwitches, int scheduleSwitches, IReadOnlyList<string> paused) => Task.CompletedTask;

    public Task RateAsync() => Task.CompletedTask;

    public Task<bool> TipAsync(string offerToken) => Task.FromResult(false);
}
