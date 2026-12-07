// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows.Interop;
using System.Windows.Media;
using DispHub.Services;

namespace DispHub.Tests;

public sealed class WindowRenderingTests
{
    [Fact]
    public void GraphicsCard_StaysOnUntilEveryLargeWindowHasClosed()
    {
        try
        {
            WindowRendering.Start();
            Assert.Equal(RenderMode.SoftwareOnly, RenderOptions.ProcessRenderMode);

            // The walkthrough, then the main window it opens as it closes.
            WindowRendering.LargeWindowOpening();
            WindowRendering.LargeWindowOpening();
            WindowRendering.LargeWindowClosed();
            Assert.Equal(RenderMode.Default, RenderOptions.ProcessRenderMode);

            WindowRendering.LargeWindowClosed();
            Assert.Equal(RenderMode.SoftwareOnly, RenderOptions.ProcessRenderMode);

            // A close too many doesn't leave the next window on the CPU.
            WindowRendering.LargeWindowClosed();
            WindowRendering.LargeWindowOpening();
            Assert.Equal(RenderMode.Default, RenderOptions.ProcessRenderMode);
            WindowRendering.LargeWindowClosed();
        }
        finally
        {
            RenderOptions.ProcessRenderMode = RenderMode.Default;
        }
    }

    [Fact]
    public void Start_ForgetsWindowsCountedBefore()
    {
        try
        {
            WindowRendering.LargeWindowOpening();

            WindowRendering.Start();
            WindowRendering.LargeWindowOpening();
            WindowRendering.LargeWindowClosed();

            Assert.Equal(RenderMode.SoftwareOnly, RenderOptions.ProcessRenderMode);
        }
        finally
        {
            WindowRendering.Start();
            RenderOptions.ProcessRenderMode = RenderMode.Default;
        }
    }
}
