// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

namespace DispHub.ViewModels;

/// <summary>
/// The handlers a main-window view model adds to events of what outlives the window (the controller, the licence),
/// taken off together when the window closes. Otherwise those would keep the closed window's pages in memory, and
/// the pages would go on updating in the background at every profile switch or app change.
/// </summary>
public sealed class Subscriptions : IDisposable
{
    private readonly List<Action> _unsubscribe = [];

    public void On(Action<EventHandler> add, Action<EventHandler> remove, EventHandler handler)
    {
        ArgumentNullException.ThrowIfNull(add);
        ArgumentNullException.ThrowIfNull(remove);
        add(handler);
        _unsubscribe.Add(() => remove(handler));
    }

    public void On<T>(Action<EventHandler<T>> add, Action<EventHandler<T>> remove, EventHandler<T> handler)
    {
        ArgumentNullException.ThrowIfNull(add);
        ArgumentNullException.ThrowIfNull(remove);
        add(handler);
        _unsubscribe.Add(() => remove(handler));
    }

    public void Dispose()
    {
        foreach (Action unsubscribe in _unsubscribe)
            unsubscribe();
        _unsubscribe.Clear();
    }
}
