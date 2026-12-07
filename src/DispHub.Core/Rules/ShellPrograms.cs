// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Frozen;

namespace DispHub.Core.Rules;

/// <summary>
/// Parts of Windows that come to the front on the way to an app: the taskbar and desktop, Start, search, Settings, the
/// touch keyboard, the lock screen and the frame around Store apps. Nobody means one of them as "the app I was using",
/// or makes a rule for it.
/// </summary>
public static class ShellPrograms
{
    private static readonly FrozenSet<string> Names = new[]
    {
        "explorer.exe",
        "ShellExperienceHost.exe",
        "StartMenuExperienceHost.exe",
        "SearchHost.exe",
        "SearchApp.exe",
        "SearchUI.exe",
        "TextInputHost.exe",
        "LockApp.exe",
        "ShellHost.exe",
        "SystemSettings.exe",
        "ApplicationFrameHost.exe",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="program"/> (a full path or a file name) is part of Windows' shell.</summary>
    public static bool Contains(string program) => Names.Contains(Path.GetFileName(program));
}
