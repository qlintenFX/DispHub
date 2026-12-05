// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Platform.Shell;

namespace DispHub.Tests.Platform;

public sealed class ForegroundStateTests
{
    private const uint Own = 10;
    private const uint Game = 20;
    private const uint Browser = 30;
    private readonly List<uint> _lookups = [];
    private readonly ForegroundState _state;

    public ForegroundStateTests()
    {
        _state = new ForegroundState(Own, processId =>
        {
            _lookups.Add(processId);
            return processId switch
            {
                Game => @"C:\Games\cs2.exe",
                Browser => @"C:\Apps\browser.exe",
                _ => @"C:\Apps\other.exe",
            };
        });
    }

    [Fact]
    public void See_AnotherProgram_ReportsIt()
    {
        Assert.True(_state.See(Game, minimised: false));
        Assert.Equal(@"C:\Games\cs2.exe", _state.Program);
        Assert.False(_state.IsMinimised);

        Assert.True(_state.See(Browser, minimised: false));
        Assert.Equal(@"C:\Apps\browser.exe", _state.Program);
    }

    [Fact]
    public void See_MinimisedWindowStillInFront_ReportsItMinimised_AndRestoredAgain()
    {
        _state.See(Game, minimised: false);

        Assert.True(_state.See(Game, minimised: true));
        Assert.Equal(@"C:\Games\cs2.exe", _state.Program);
        Assert.True(_state.IsMinimised);

        Assert.True(_state.See(Game, minimised: false));
        Assert.False(_state.IsMinimised);
        Assert.Equal([Game], _lookups); // the same process: its path isn't looked up again
    }

    [Fact]
    public void See_OwnWindows_KeepTheAppBehindThem()
    {
        _state.See(Game, minimised: false);

        Assert.False(_state.See(Own, minimised: false));
        Assert.False(_state.See(0, minimised: false));
        Assert.Equal(@"C:\Games\cs2.exe", _state.Program);
        Assert.Equal(Game, _state.ProcessId);
    }

    [Fact]
    public void See_TheSameAgain_IsNoChange()
    {
        _state.See(Game, minimised: false);

        Assert.False(_state.See(Game, minimised: false));
        Assert.Single(_lookups);
    }

    [Fact]
    public void See_AnotherProcessOfTheSameProgram_IsNoChange()
    {
        var state = new ForegroundState(Own, processId => processId == Game ? @"C:\Games\cs2.exe" : @"C:\Games\CS2.EXE");
        state.See(Game, minimised: false);

        Assert.False(state.See(Game + 1, minimised: false));
        Assert.Equal(Game + 1, state.ProcessId);
    }

    [Fact]
    public void Differs_TellsTheBackgroundCheckWhetherToLook()
    {
        _state.See(Game, minimised: false);

        Assert.False(_state.Differs(Game, minimised: false));
        Assert.True(_state.Differs(Game, minimised: true));
        Assert.True(_state.Differs(Browser, minimised: false));
        Assert.False(_state.Differs(Own, minimised: false));
    }
}
