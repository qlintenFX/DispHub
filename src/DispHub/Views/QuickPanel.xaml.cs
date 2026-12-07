// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using System.Drawing;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DispHub.Platform.Shell;
using DispHub.ViewModels;

namespace DispHub.Views;

/// <summary>
/// The quick panel from the notification area, placed next to the taskbar like Windows' own flyouts. It closes when
/// it loses focus or on Esc. The tray keeps this one window for the whole session, so it only ever hides.
/// </summary>
public partial class QuickPanel : Wpf.Ui.Controls.FluentWindow
{
    private const double Gap = 12;
    private readonly QuickPanelViewModel _viewModel;
    private DateTime _hiddenAt;

    public QuickPanel(QuickPanelViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        viewModel.CloseRequested += (_, _) => HideAnimated();
        Deactivated += (_, _) => HideAnimated();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                HideAnimated();
        };
        SourceInitialized += (_, _) => WindowHelpers.MakeToolWindow(new WindowInteropHelper(this).Handle);
    }

    /// <summary>Shows the panel, or hides it when it's open (a second click on the icon).</summary>
    public void Toggle()
    {
        // Clicking the icon first deactivates the panel; don't reopen it straight away.
        if (IsVisible || DateTime.UtcNow - _hiddenAt < TimeSpan.FromMilliseconds(250))
        {
            HideAnimated();
            return;
        }
        _viewModel.IsOpen = true;
        _viewModel.Refresh();
        Opacity = 0;
        Show();
        UpdateLayout();

        (Rectangle monitor, Rectangle work) = WindowHelpers.ScreenUnderCursor();
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int width = (int)Math.Ceiling(ActualWidth * scale);
        int height = (int)Math.Ceiling(ActualHeight * scale);
        int gap = (int)(Gap * scale);
        bool taskbarTop = work.Top > monitor.Top;
        bool taskbarLeft = work.Left > monitor.Left;
        int x = taskbarLeft ? work.Left + gap : work.Right - width - gap;
        int y = taskbarTop ? work.Top + gap : work.Bottom - height - gap;
        WindowHelpers.PlaceOnTop(new WindowInteropHelper(this).Handle, new Rectangle(x, y, width, height));
        Activate();
        // Open with nothing focused. WPF would put focus back on the last button used and, after keyboard input,
        // draw its focus box there, left behind by the slide below. Tab still moves into the panel.
        Keyboard.Focus(Root);

        // Slide in from the taskbar.
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(taskbarTop ? -16 : 16, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
    }

    /// <summary>Alt+F4 hides the panel like Esc: a closed window could never be shown from the tray again.</summary>
    /// <remarks>WPF ignores the cancel when the app itself shuts down.</remarks>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel = true;
        HideAnimated();
    }

    private void HideAnimated()
    {
        if (!IsVisible)
            return;
        _hiddenAt = DateTime.UtcNow;
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(100));
        fade.Completed += (_, _) =>
        {
            Hide();
            _viewModel.IsOpen = false;
            BeginAnimation(OpacityProperty, null);
        };
        BeginAnimation(OpacityProperty, fade);
    }
}
