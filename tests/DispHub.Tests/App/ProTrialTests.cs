// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Core.Config;
using DispHub.Core.Licensing;
using DispHub.Core.Model;
using DispHub.Localization;
using DispHub.Platform.Store;
using DispHub.Services;
using DispHub.Tests.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace DispHub.Tests.App;

public sealed class ProTrialTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeLicenseService _license = new(startAsPro: false);
    private readonly AppController _app;
    private readonly List<string> _notices = [];

    public ProTrialTests()
    {
        _app = new AppController(new ConfigStore(_dir.Path), new AppControllerTests.FakeColors(), _license, new AppControllerTests.FakeForeground(), NullLogger<AppController>.Instance, _time);
        _app.Start(new AppControllerTests.FakeHotkeys());
    }

    public void Dispose()
    {
        _app.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void TrialThatEndedWhileClosed_IsNotifiedOnce()
    {
        ProTrial trial = Trial(firstRun: _time.GetUtcNow() - FeatureGate.TrialLength - TimeSpan.FromDays(1));

        trial.NotifyWhenEnded(Notify, () => { });
        trial.NotifyWhenEnded(Notify, () => { });

        Assert.Equal(["Your Pro trial has ended"], _notices);
    }

    [Fact]
    public void RunningTrial_IsNotNotified()
    {
        ProTrial trial = Trial(firstRun: _time.GetUtcNow() - TimeSpan.FromDays(2));

        trial.NotifyWhenEnded(Notify, () => { });

        Assert.Empty(_notices);
    }

    [Fact]
    public void ProBuyer_IsNotNotified()
    {
        _license.PurchaseProAsync(0);
        ProTrial trial = Trial(firstRun: _time.GetUtcNow() - TimeSpan.FromDays(30));

        trial.NotifyWhenEnded(Notify, () => { });

        Assert.Empty(_notices);
    }

    [Fact]
    public void BeforeTheStoreAnswers_NothingIsSaid_InCaseThisIsABuyer()
    {
        _license.Unknown();
        ProTrial trial = Trial(firstRun: _time.GetUtcNow() - TimeSpan.FromDays(30));

        trial.NotifyWhenEnded(Notify, () => { });
        Assert.Empty(_notices);

        _license.Answer();
        // The controller hears of the licence through the dispatcher.
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background, TestContext.Current.CancellationToken);
        Assert.Single(_notices);
    }

    [Fact]
    public void WithoutTheIcon_ItTriesAgainNextTime()
    {
        ProTrial trial = Trial(firstRun: _time.GetUtcNow() - TimeSpan.FromDays(30));

        trial.NotifyWhenEnded((_, _, _) => false, () => { });
        trial.NotifyWhenEnded(Notify, () => { });

        Assert.Single(_notices);
    }

    [Fact]
    public void Paused_NamesTheScheduleThenAppsAndProfilesPastTheFreeOnes()
    {
        var config = new AppConfig
        {
            Schedule = new ScheduleConfig { Enabled = true, Slots = [new ScheduleSlot()] },
            AppRules =
            [
                new AppRule { Executable = "free.exe" },
                new AppRule { Executable = "discord.exe" },
                new AppRule { Executable = "off.exe", Enabled = false },
            ],
            Profiles = [Named("Day"), Named("Night"), Named("Game"), Named("Movie"), Named("Reading")],
        };

        IReadOnlyList<string> paused = ProTrial.Paused(config, rule => Path.GetFileNameWithoutExtension(rule.Executable));

        Assert.Equal([Loc.Get("Trial_PausedSchedule"), "discord", "Movie", "Reading"], paused);
    }

    [Fact]
    public void Paused_NothingWithinTheFreeVersion()
    {
        var config = new AppConfig
        {
            Schedule = new ScheduleConfig { Enabled = false, Slots = [new ScheduleSlot()] },
            AppRules = [new AppRule { Executable = "free.exe" }],
            Profiles = [new Profile { Name = "Day" }],
        };

        Assert.Empty(ProTrial.Paused(config, rule => rule.Executable));
    }

    [Theory]
    [InlineData(new[] { "A" }, "A")]
    [InlineData(new[] { "A", "B" }, "A|B")]
    [InlineData(new[] { "A", "B", "C" }, "A, B|C")]
    public void List_JoinsUpToThreeNames(string[] names, string expected)
    {
        string[] parts = expected.Split('|');
        string want = parts.Length == 1 ? parts[0] : Loc.Format("List_And", parts[0].Replace(", ", Loc.Get("List_Separator"), StringComparison.Ordinal), parts[1]);

        Assert.Equal(want, ProTrial.List(names));
    }

    [Fact]
    public void List_CountsTheRestPastThree() =>
        Assert.Equal(
            Loc.Format("List_More", string.Join(Loc.Get("List_Separator"), "A", "B", "C"), 2),
            ProTrial.List(["A", "B", "C", "D", "E"]));

    private static Profile Named(string name) => new() { Name = name };

    private ProTrial Trial(DateTimeOffset firstRun)
    {
        string path = Path.Combine(_dir.Path, "state.json");
        JsonFiles.WriteState(path, new AppStateData { FirstRunUtc = firstRun });
        var state = new AppState(_time, new NoFirstRunMarker(), path);
        var trial = new ProTrial(_app, _license, state, new NoUpgrade(), _time);
        trial.Attach(fakeStore: null);
        return trial;
    }

    private bool Notify(string title, string text, Action open)
    {
        _notices.Add(title);
        return true;
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
