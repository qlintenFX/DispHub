// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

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
/// it loses focus or on Esc.
/// </summary>
public partial class QuickPanel : Wpf.Ui.Controls.FluentWindow
{
    private const double Gap = 12;
    private readonly QuickPanelViewModel _viewModel;
    private bool _closing;
    private bool _closed;

    public QuickPanel(QuickPanelViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        viewModel.CloseRequested += OnCloseRequested;
        Deactivated += (_, _) => CloseAnimated();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                CloseAnimated();
        };
        SourceInitialized += (_, _) => WindowHelpers.MakeToolWindow(new WindowInteropHelper(this).Handle);
    }

    /// <summary>Shows the panel next to the taskbar and slides it in.</summary>
    public void ShowPanel()
    {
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

    /// <summary>Fades the panel out and closes it so its window, GPU surfaces and preview bitmaps are released.</summary>
    public void CloseAnimated()
    {
        if (_closing || !IsVisible)
            return;
        _closing = true;
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(100));
        fade.Completed += (_, _) =>
        {
            if (!_closed)
                Close();
        };
        BeginAnimation(OpacityProperty, fade);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        _closed = true;
        _viewModel.CloseRequested -= OnCloseRequested;
        BeginAnimation(OpacityProperty, null);
        Slide.BeginAnimation(TranslateTransform.YProperty, null);
        DataContext = null;
        _viewModel.Dispose();
        base.OnClosed(e);
    }

    private void OnCloseRequested(object? sender, EventArgs e) => CloseAnimated();
}
