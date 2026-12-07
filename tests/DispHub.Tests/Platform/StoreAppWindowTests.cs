// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using DispHub.Platform.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace DispHub.Tests.Platform;

/// <summary>A Store app's window is a frame that belongs to ApplicationFrameHost; the app is the window inside it.</summary>
public sealed unsafe class StoreAppWindowTests
{
    [Fact]
    public void StoreApp_IsTheWindowInsideItsFrame()
    {
        using var frame = new TestWindow(ForegroundWatcher.StoreAppFrame);
        using var app = new TestWindow(ForegroundWatcher.StoreAppWindow, frame);

        Assert.Equal(app.Handle, ForegroundWatcher.StoreAppIn(frame.Handle));
    }

    [Fact]
    public void MinimisedStoreApp_IsItsFrame()
    {
        // Windows takes the app's own window out of the frame while it's minimised.
        using var frame = new TestWindow(ForegroundWatcher.StoreAppFrame);

        Assert.Equal(frame.Handle, ForegroundWatcher.StoreAppIn(frame.Handle));
    }

    [Fact]
    public void OtherWindows_AreThemselves()
    {
        using var window = new TestWindow("DispHubTestWindow");
        using var child = new TestWindow(ForegroundWatcher.StoreAppWindow, window);

        Assert.Equal(window.Handle, ForegroundWatcher.StoreAppIn(window.Handle));
    }

    /// <summary>A window of the given class that is never shown.</summary>
    private sealed class TestWindow : IDisposable
    {
        private static readonly HashSet<string> Registered = [];

        public TestWindow(string className, TestWindow? parent = null)
        {
            lock (Registered)
            {
                if (Registered.Add(className))
                    Register(className);
            }
            Handle = PInvoke.CreateWindowEx(0, className, null, parent is null ? WINDOW_STYLE.WS_OVERLAPPED : WINDOW_STYLE.WS_CHILD,
                0, 0, 10, 10, parent?.Handle ?? HWND.Null, null, null, null);
            Assert.False(Handle.IsNull);
        }

        public HWND Handle { get; }

        public void Dispose() => PInvoke.DestroyWindow(Handle);

        private static void Register(string className)
        {
            fixed (char* name = className)
            {
                var type = new WNDCLASSEXW
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW),
                    lpfnWndProc = (delegate* unmanaged[Stdcall]<HWND, uint, WPARAM, LPARAM, LRESULT>)NativeLibrary.GetExport(NativeLibrary.Load("user32.dll"), "DefWindowProcW"),
                    lpszClassName = name,
                };
                Assert.NotEqual(0, PInvoke.RegisterClassEx(type));
            }
        }
    }
}
