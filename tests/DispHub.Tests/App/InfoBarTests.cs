// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Controls;

namespace DispHub.Tests.App;

[Collection(PreviewTests.Previews)]
public sealed class InfoBarTests
{
    [Fact]
    public void ShowsTheButtonPutInIt() => PreviewTests.OnSta(() =>
    {
        var action = new System.Windows.Controls.Button { Content = "Allow full range" };
        var bar = new InfoBar { Title = "Title", Message = "Message", IsOpen = true, Content = action };
        var host = new Border { Child = bar, Width = 600, Resources = DispHubResources() };

        host.Measure(new Size(600, 400));
        host.Arrange(new Rect(host.DesiredSize));

        Assert.True(IsBelow(action, bar));
        Assert.True(action.ActualWidth > 0);
    });

    [Fact]
    public void LeavesNoGapWithoutAButton() => PreviewTests.OnSta(() =>
    {
        var bar = new InfoBar { Title = "Title", Message = "Message", IsOpen = true };
        var host = new Border { Child = bar, Width = 600, Resources = DispHubResources() };

        host.Measure(new Size(600, 400));
        host.Arrange(new Rect(host.DesiredSize));

        var action = (ContentPresenter)bar.Template.FindName("Action", bar);
        Assert.Equal(Visibility.Collapsed, action.Visibility);
    });

    private static ResourceDictionary DispHubResources()
    {
        var resources = new ResourceDictionary();
        resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Dark });
        resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
        resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/DispHub;component/Resources/Styles.xaml") });
        return resources;
    }

    private static bool IsBelow(DependencyObject child, DependencyObject ancestor)
    {
        for (DependencyObject? node = child; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node == ancestor)
                return true;
        }
        return false;
    }
}
