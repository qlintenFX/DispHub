// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows.Media.Imaging;
using DispHub.Controls;
using DispHub.Core.Color;

namespace DispHub.Tests.App;

/// <summary>
/// Tests that render previews share <see cref="ColorPreview"/>'s caches, which in DispHub only the UI thread uses, so
/// they run one at a time in this collection.
/// </summary>
[Collection(Previews)]
public sealed class PreviewTests
{
    internal const string Previews = "Colour previews";

    [Fact]
    public void Release_LetsGoOfThePictures_AndTheyComeBackWhenNeeded() => OnSta(() =>
    {
        var warm = new ColorSettings(TemperatureK: 4000);
        BitmapSource first = ColorPreview.Render(warm);
        Assert.Same(first, ColorPreview.Render(warm));

        ColorPreview.Release();
        BitmapSource again = ColorPreview.Render(warm);

        Assert.NotSame(first, again);
        Assert.Equal(first.PixelWidth, again.PixelWidth);
    });

    /// <summary>Runs WPF code on a thread of its own: WPF needs STA.</summary>
    internal static void OnSta(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // WPF's Application class registers pack: URIs, which DispHub's pictures are read through.
                _ = System.Windows.Application.Current;
                test();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            throw failure;
    }
}
