// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Platform.Shell;

namespace DispHub.Tests.Platform;

public sealed class ProgramInfoTests
{
    [Fact]
    public void Find_ARunningProgramByItsName()
    {
        // This test runs inside a program that is certainly running.
        string self = Path.GetFileName(Environment.ProcessPath!);

        Assert.Equal(Environment.ProcessPath, ProgramInfo.Find(self), StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-real-program-4f1c2a.exe")]
    public void Find_NothingForUnknownNames(string name) => Assert.Null(ProgramInfo.Find(name));

    [Theory]
    [InlineData(@"C:\Program Files\VideoLAN\VLC\vlc.exe", true)]
    [InlineData(@"C:\Program Files\Installer Tools\tool.exe", true)]
    [InlineData(@"C:\Program Files\Foo\unins000.exe", false)]
    [InlineData(@"C:\Program Files\Foo\Uninstall.exe", false)]
    [InlineData(@"C:\Windows\Installer\{90160000-0011-0000-1000-0000000FF1CE}\xlicons.exe", false)]
    [InlineData(@"C:\ProgramData\Package Cache\{5af95fd8-a22e-458f-acee-c61bd787178e}\VC_redist.x64.exe", false)]
    [InlineData(@"C:\Users\Someone\AppData\Local\Roblox\Versions\version-1\RobloxPlayerInstaller.exe", false)]
    [InlineData(@"C:\Users\Someone\AppData\Local\Microsoft\OneDrive\OneDriveSetup.exe", false)]
    [InlineData(@"C:\Windows\explorer.exe", false)]
    [InlineData(@"C:\Program Files\Foo\foo.ico", false)]
    public void IsApp_LeavesOutUninstallersAndWindowsParts(string path, bool app) =>
        Assert.Equal(app, ProgramInfo.IsApp(path, @"C:\Windows\Installer", @"C:\ProgramData\Package Cache"));

    [Fact]
    public void Installed_ListsOnlyAppsThatExist()
    {
        // Whatever this PC has installed: every entry is an app on disk, listed once.
        IReadOnlyList<InstalledProgram> installed = ProgramInfo.Installed();

        Assert.All(installed, p => Assert.True(File.Exists(p.Path) && p.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase), p.Path));
        Assert.Equal(installed.Count, installed.Select(p => p.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void GenericIcon_IsWindowsOwnProgramIcon()
    {
        nint icon = ProgramInfo.GenericIcon(64);
        try
        {
            Assert.NotEqual(0, icon);
        }
        finally
        {
            ProgramInfo.DestroyIcon(icon);
        }
    }
}
