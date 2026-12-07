// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Services;

namespace DispHub.Tests.App;

/// <summary>An upgrade service that shows nothing, for view models that only need one.</summary>
internal sealed class NoUpgrade : IUpgradeService
{
    public void ShowUpgrade(string feature)
    {
    }

    public Task PurchaseAsync() => Task.CompletedTask;

    public Task ShowTrialEndedAsync(int appSwitches, int scheduleSwitches, IReadOnlyList<string> paused) => Task.CompletedTask;

    public Task RateAsync() => Task.CompletedTask;

    public Task<bool> TipAsync(string offerToken) => Task.FromResult(false);
}
