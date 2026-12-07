// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Core.Rules;

namespace DispHub.Tests.Core;

public sealed class ShellProgramsTests
{
    [Theory]
    [InlineData(@"C:\Windows\explorer.exe")]
    [InlineData(@"C:\WINDOWS\EXPLORER.EXE")]
    [InlineData(@"C:\Windows\SystemApps\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\SearchHost.exe")]
    [InlineData("StartMenuExperienceHost.exe")]
    public void Contains_TheTaskbarStartAndSearch(string program) => Assert.True(ShellPrograms.Contains(program));

    [Theory]
    [InlineData(@"C:\Games\cs2.exe")]
    [InlineData(@"C:\Program Files\Mozilla Firefox\firefox.exe")]
    [InlineData("explorer.exe.bak")]
    public void Contains_NoOtherProgram(string program) => Assert.False(ShellPrograms.Contains(program));
}
