using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace _1RM.Utils.Fluent
{
    public enum FluentBackdropType
    {
        None = 1,
        Auto = 0,
        Mica = 2,
        Acrylic = 3,
        Tabbed = 4
    }

    public enum FluentCornerPreference
    {
        Default = 0,
        DoNotRound = 1,
        Round = 2,
        RoundSmall = 3
    }

    public static class FluentWindowHelper
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

        private const int WM_SIZE = 0x0005;
        private const int WM_ACTIVATE = 0x0006;
        private const int WM_SETTINGCHANGE = 0x001A;
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_NCLBUTTONDOWN = 0x00A1;
        private const int WM_NCLBUTTONUP = 0x00A2;
        private const int WM_NCRBUTTONDOWN = 0x00A4;
        private const int WM_NCRBUTTONUP = 0x00A5;
        // Undocumented UxTheme messages that paint classic non-client caption buttons / border
        // when DWM non-client rendering is disabled (GlassFrameThickness=0) and e.g. EnableMenuItem runs.
        private const int WM_NCUAHDRAWCAPTION = 0x00AE;
        private const int WM_NCUAHDRAWFRAME = 0x00AF;
        private const int WM_NCMOUSELEAVE = 0x02A2;
        private const int WM_MOUSELEAVE = 0x02A3;
        private const int WM_THEMECHANGED = 0x031A;
        private const int WM_DWMCOMPOSITIONCHANGED = 0x031E;
        private const int HTMAXBUTTON = 9;
        private const uint TME_LEAVE = 0x00000002;
        private const uint TME_NONCLIENT = 0x00000010;

        private static readonly object TrackedLock = new();
        private static readonly List<WeakReference<Window>> TrackedWindows = new();

        public static bool IsWindows11 => Environment.OSVersion.Platform == PlatformID.Win32NT && Environment.OSVersion.Version.Build >= 22000;
        public static bool IsBackdropSupported => Environment.OSVersion.Platform == PlatformID.Win32NT && Environment.OSVersion.Version.Build >= 22621;

        public static event Action? SystemThemeChanged;

        #region Attached Properties

        public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(FluentWindowHelper),
            new PropertyMetadata(false, OnIsEnabledChanged));

        public static bool GetIsEnabled(Window window) => (bool)window.GetValue(IsEnabledProperty);
        public static void SetIsEnabled(Window window, bool value) => window.SetValue(IsEnabledProperty, value);

        public static readonly DependencyProperty BackdropTypeProperty = DependencyProperty.RegisterAttached(
            "BackdropType",
            typeof(FluentBackdropType),
            typeof(FluentWindowHelper),
            new PropertyMetadata(FluentBackdropType.Mica, OnWindowAppearancePropertyChanged));

        public static FluentBackdropType GetBackdropType(Window window) => (FluentBackdropType)window.GetValue(BackdropTypeProperty);
        public static void SetBackdropType(Window window, FluentBackdropType value) => window.SetValue(BackdropTypeProperty, value);

        public static readonly DependencyProperty CornerPreferenceProperty = DependencyProperty.RegisterAttached(
            "CornerPreference",
            typeof(FluentCornerPreference),
            typeof(FluentWindowHelper),
            new PropertyMetadata(FluentCornerPreference.Round, OnWindowAppearancePropertyChanged));

        public static FluentCornerPreference GetCornerPreference(Window window) => (FluentCornerPreference)window.GetValue(CornerPreferenceProperty);
        public static void SetCornerPreference(Window window, FluentCornerPreference value) => window.SetValue(CornerPreferenceProperty, value);

        public static readonly DependencyProperty SnapLayoutMaximizeButtonProperty = DependencyProperty.RegisterAttached(
            "SnapLayoutMaximizeButton",
            typeof(Button),
            typeof(FluentWindowHelper),
            new PropertyMetadata(null));

        public static Button? GetSnapLayoutMaximizeButton(Window window) => (Button?)window.GetValue(SnapLayoutMaximizeButtonProperty);
        public static void SetSnapLayoutMaximizeButton(Window window, Button? value) => window.SetValue(SnapLayoutMaximizeButtonProperty, value);

        public static readonly DependencyProperty IsCaptionHoveredProperty = DependencyProperty.RegisterAttached(
            "IsCaptionHovered",
            typeof(bool),
            typeof(FluentWindowHelper),
            new PropertyMetadata(false));

        public static bool GetIsCaptionHovered(DependencyObject obj) => (bool)obj.GetValue(IsCaptionHoveredProperty);
        public static void SetIsCaptionHovered(DependencyObject obj, bool value) => obj.SetValue(IsCaptionHoveredProperty, value);

        public static readonly DependencyProperty IsCaptionPressedProperty = DependencyProperty.RegisterAttached(
            "IsCaptionPressed",
            typeof(bool),
            typeof(FluentWindowHelper),
            new PropertyMetadata(false));

        public static bool GetIsCaptionPressed(DependencyObject obj) => (bool)obj.GetValue(IsCaptionPressedProperty);
        public static void SetIsCaptionPressed(DependencyObject obj, bool value) => obj.SetValue(IsCaptionPressedProperty, value);

        private static readonly DependencyProperty HookDelegateProperty = DependencyProperty.RegisterAttached(
            "HookDelegate",
            typeof(HwndSourceHook),
            typeof(FluentWindowHelper),
            new PropertyMetadata(null));

        #endregion

        private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Window window || e.NewValue is not true)
                return;

            TrackWindow(window);
            window.SourceInitialized -= Window_SourceInitialized;
            window.SourceInitialized += Window_SourceInitialized;
            window.Loaded -= Window_Loaded;
            window.Loaded += Window_Loaded;
            window.ContentRendered -= Window_ContentRendered;
            window.ContentRendered += Window_ContentRendered;

            if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
            {
                AttachHook(window);
                ApplyWindowAppearance(window);
            }
        }

        private static void OnWindowAppearancePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Window window && GetIsEnabled(window))
            {
                ApplyWindowAppearance(window);
            }
        }

        private static void Window_SourceInitialized(object? sender, EventArgs e)
        {
            if (sender is Window window)
            {
                AttachHook(window);
                ApplyWindowAppearance(window);
            }
        }

        private static void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is Window window)
            {
                // Auto-discover conventional maximize button name for Windows 11 Snap Layouts
                if (GetSnapLayoutMaximizeButton(window) == null && window.FindName("BtnMaximize") is Button btn)
                {
                    SetSnapLayoutMaximizeButton(window, btn);
                }
                // Re-attach so our hook sits ahead of WindowChromeWorker (HwndSource invokes hooks LIFO),
                // allowing HTMAXBUTTON (Win11 Snap Layouts) and the lParam overflow guard to run first.
                AttachHook(window, promoteToFront: true);
                ApplyWindowAppearance(window);

                // WPF sizes SizeToContent windows with default non-client frame metrics before
                // WindowChrome removes them, leaving an empty right/bottom strip until the next measure pass.
                if (!window.AllowsTransparency && window.SizeToContent != SizeToContent.Manual && window.WindowState == WindowState.Normal)
                {
                    window.Dispatcher.BeginInvoke(() => RefreshSizeToContent(window), DispatcherPriority.Render);
                }
            }
        }

        private static void Window_ContentRendered(object? sender, EventArgs e)
        {
            if (sender is Window window)
            {
                RefreshSizeToContent(window);
            }
        }

        private static void RefreshSizeToContent(Window window)
        {
            try
            {
                if (!window.IsVisible || window.AllowsTransparency || window.WindowState != WindowState.Normal)
                    return;
                var stc = window.SizeToContent;
                if (stc == SizeToContent.Manual)
                    return;

                if (window.Content is FrameworkElement content && content.ActualWidth > 0 && content.ActualHeight > 0)
                {
                    bool widthMismatch = stc is SizeToContent.Width or SizeToContent.WidthAndHeight
                                         && Math.Abs(window.ActualWidth - content.ActualWidth) > 1.5;
                    bool heightMismatch = stc is SizeToContent.Height or SizeToContent.WidthAndHeight
                                          && Math.Abs(window.ActualHeight - content.ActualHeight) > 1.5;
                    if (!widthMismatch && !heightMismatch)
                        return;
                }

                window.InvalidateMeasure();
            }
            catch
            {
                // ignored during window teardown
            }
        }

        private static void TrackWindow(Window window)
        {
            lock (TrackedLock)
            {
                TrackedWindows.RemoveAll(wr => !wr.TryGetTarget(out var target) || ReferenceEquals(target, window));
                TrackedWindows.Add(new WeakReference<Window>(window));
            }
        }

        public static void RefreshAllWindows()
        {
            var snapshot = new List<Window>();
            lock (TrackedLock)
            {
                for (int i = TrackedWindows.Count - 1; i >= 0; i--)
                {
                    if (TrackedWindows[i].TryGetTarget(out var w))
                        snapshot.Add(w);
                    else
                        TrackedWindows.RemoveAt(i);
                }
            }

            if (Application.Current?.Windows != null)
            {
                foreach (Window w in Application.Current.Windows)
                {
                    if (GetIsEnabled(w) && !snapshot.Contains(w))
                        snapshot.Add(w);
                }
            }

            foreach (var window in snapshot)
            {
                try
                {
                    if (window.Dispatcher.CheckAccess())
                        ApplyWindowAppearance(window);
                    else
                        window.Dispatcher.BeginInvoke(() => ApplyWindowAppearance(window));
                }
                catch
                {
                    // ignored during window teardown
                }
            }
        }

        public static bool IsSystemAppsDarkMode()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key?.GetValue("AppsUseLightTheme") is int value)
                {
                    return value == 0;
                }
            }
            catch
            {
                // ignored
            }
            return false;
        }

        public static bool IsEffectiveDarkMode()
        {
#if NET9_0_OR_GREATER
            var app = Application.Current;
            if (app != null)
            {
                var mode = app.ThemeMode;
                if (mode == ThemeMode.Dark) return true;
                if (mode == ThemeMode.Light) return false;
            }
#endif
            return IsSystemAppsDarkMode();
        }

        public static void ApplyWindowAppearance(Window window)
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero)
                    return;

                bool isDark = IsEffectiveDarkMode();
                int darkVal = isDark ? 1 : 0;
                _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkVal, sizeof(int));

                // Layered transparent windows (e.g. LauncherWindowView with side-by-side floating cards)
                // manage their own rounded shapes and must not have DWM backdrops applied.
                if (window.AllowsTransparency)
                    return;

                if (IsWindows11)
                {
                    int corner = (int)GetCornerPreference(window);
                    _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
                }

                var backdrop = GetBackdropType(window);
                if (IsBackdropSupported && backdrop != FluentBackdropType.None)
                {
                    if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is HwndTarget target)
                    {
                        target.BackgroundColor = Colors.Transparent;
                    }
                    window.SetCurrentValue(Control.BackgroundProperty, Brushes.Transparent);

                    var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                    _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);

                    int backdropVal = (int)backdrop;
                    _ = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropVal, sizeof(int));
                }
                else
                {
                    if (IsBackdropSupported)
                    {
                        int none = (int)FluentBackdropType.None;
                        _ = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref none, sizeof(int));
                    }
                    if (Application.Current?.TryFindResource("ApplicationBackgroundBrush") is Brush fallback)
                    {
                        window.SetCurrentValue(Control.BackgroundProperty, fallback);
                    }
                }
            }
            catch
            {
                // Transient DWM failures (e.g. RDP lock/unlock) are harmless and re-applied on WM_DWMCOMPOSITIONCHANGED.
            }
        }

        private static void AttachHook(Window window, bool promoteToFront = false)
        {
            var source = PresentationSource.FromVisual(window) as HwndSource;
            if (source == null)
                return;

            if (window.GetValue(HookDelegateProperty) is HwndSourceHook existing)
            {
                if (promoteToFront)
                {
                    source.RemoveHook(existing);
                    source.AddHook(existing);
                }
                return;
            }

            var hook = new HwndSourceHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                WndProc(window, hwnd, msg, wParam, lParam, ref handled));
            window.SetValue(HookDelegateProperty, hook);
            source.AddHook(hook);

            window.Closed += (_, _) =>
            {
                try
                {
                    source.RemoveHook(hook);
                }
                catch
                {
                    // ignored
                }
                window.ClearValue(HookDelegateProperty);
            };
        }

        private static IntPtr WndProc(Window window, IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            switch (msg)
            {
                case WM_SETTINGCHANGE:
                    if (lParam != IntPtr.Zero)
                    {
                        var area = Marshal.PtrToStringUni(lParam);
                        if (string.Equals(area, "ImmersiveColorSet", StringComparison.OrdinalIgnoreCase))
                        {
                            window.Dispatcher.BeginInvoke(() =>
                            {
                                SystemThemeChanged?.Invoke();
                                ApplyWindowAppearance(window);
                            });
                        }
                    }
                    break;

                case WM_DWMCOMPOSITIONCHANGED:
                case WM_THEMECHANGED:
                    window.Dispatcher.BeginInvoke(() => ApplyWindowAppearance(window));
                    break;

                case WM_NCUAHDRAWCAPTION:
                case WM_NCUAHDRAWFRAME:
                    if (!window.AllowsTransparency)
                    {
                        handled = true;
                        return IntPtr.Zero;
                    }
                    break;

                case WM_SIZE:
                    if (IsBackdropSupported && !window.AllowsTransparency && GetBackdropType(window) != FluentBackdropType.None)
                    {
                        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                        _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);
                    }
                    break;

                case WM_NCHITTEST:
                    {
                        // Guard against OverflowException in WPF's WindowChromeWorker._HandleNCHitTest
                        // under CheckForOverflowUnderflow=True on multi-monitor negative coordinates
                        // (also covers WindowBase subclasses such as GuidanceWindow).
                        try
                        {
                            _ = lParam.ToInt32();
                        }
                        catch (OverflowException)
                        {
                            handled = true;
                            return IntPtr.Zero;
                        }

                        if (IsWindows11 && !window.AllowsTransparency &&
                            window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip)
                        {
                            var maxBtn = GetSnapLayoutMaximizeButton(window);
                            if (maxBtn != null && maxBtn.IsVisible && maxBtn.IsEnabled && PresentationSource.FromVisual(maxBtn) != null)
                            {
                                long lp = lParam.ToInt64();
                                int screenX = unchecked((short)(lp & 0xFFFF));
                                int screenY = unchecked((short)((lp >> 16) & 0xFFFF));
                                try
                                {
                                    var pt = maxBtn.PointFromScreen(new Point(screenX, screenY));
                                    bool inside = pt.X >= 0 && pt.X <= maxBtn.ActualWidth && pt.Y >= 0 && pt.Y <= maxBtn.ActualHeight;
                                    if (inside)
                                    {
                                        if (!GetIsCaptionHovered(maxBtn))
                                        {
                                            SetIsCaptionHovered(maxBtn, true);
                                            var tme = new TRACKMOUSEEVENT
                                            {
                                                cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(),
                                                dwFlags = TME_LEAVE | TME_NONCLIENT,
                                                hwndTrack = hwnd
                                            };
                                            _ = TrackMouseEvent(ref tme);
                                        }
                                        handled = true;
                                        return new IntPtr(HTMAXBUTTON);
                                    }
                                    if (GetIsCaptionHovered(maxBtn))
                                    {
                                        SetIsCaptionHovered(maxBtn, false);
                                        SetIsCaptionPressed(maxBtn, false);
                                    }
                                }
                                catch
                                {
                                    // ignored
                                }
                            }
                        }
                    }
                    break;

                case WM_NCLBUTTONDOWN:
                    if (wParam.ToInt64() == HTMAXBUTTON)
                    {
                        var maxBtn = GetSnapLayoutMaximizeButton(window);
                        if (maxBtn != null && maxBtn.IsVisible && maxBtn.IsEnabled)
                        {
                            SetIsCaptionPressed(maxBtn, true);
                            handled = true;
                        }
                    }
                    break;

                case WM_NCLBUTTONUP:
                    if (wParam.ToInt64() == HTMAXBUTTON)
                    {
                        var maxBtn = GetSnapLayoutMaximizeButton(window);
                        if (maxBtn != null && maxBtn.IsVisible && maxBtn.IsEnabled)
                        {
                            bool wasPressed = GetIsCaptionPressed(maxBtn);
                            SetIsCaptionPressed(maxBtn, false);
                            SetIsCaptionHovered(maxBtn, false);
                            if (wasPressed)
                            {
                                // Use UIAutomation InvokeProvider so BOTH Click handlers and Button.Command execute.
                                var peer = new ButtonAutomationPeer(maxBtn);
                                if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoker)
                                {
                                    invoker.Invoke();
                                }
                                else
                                {
                                    maxBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, maxBtn));
                                    if (maxBtn.Command?.CanExecute(maxBtn.CommandParameter) == true)
                                    {
                                        maxBtn.Command.Execute(maxBtn.CommandParameter);
                                    }
                                }
                            }
                            handled = true;
                        }
                    }
                    break;

                case WM_NCRBUTTONDOWN:
                    if (wParam.ToInt64() == HTMAXBUTTON)
                    {
                        var maxBtn = GetSnapLayoutMaximizeButton(window);
                        if (maxBtn != null && HasRightClickBinding(maxBtn))
                        {
                            handled = true;
                        }
                    }
                    break;

                case WM_NCRBUTTONUP:
                    if (wParam.ToInt64() == HTMAXBUTTON)
                    {
                        var maxBtn = GetSnapLayoutMaximizeButton(window);
                        if (maxBtn != null && TryExecuteRightClickBinding(maxBtn))
                        {
                            handled = true;
                        }
                    }
                    break;

                case WM_ACTIVATE:
                    if ((wParam.ToInt64() & 0xFFFF) == 0)
                    {
                        var maxBtn = GetSnapLayoutMaximizeButton(window);
                        if (maxBtn != null)
                        {
                            SetIsCaptionHovered(maxBtn, false);
                            SetIsCaptionPressed(maxBtn, false);
                        }
                    }
                    break;

                case WM_NCMOUSELEAVE:
                case WM_MOUSELEAVE:
                    {
                        var maxBtn = GetSnapLayoutMaximizeButton(window);
                        if (maxBtn != null)
                        {
                            SetIsCaptionHovered(maxBtn, false);
                            SetIsCaptionPressed(maxBtn, false);
                        }
                    }
                    break;
            }

            return IntPtr.Zero;
        }

        private static bool HasRightClickBinding(UIElement element)
        {
            foreach (InputBinding ib in element.InputBindings)
            {
                if (ib is MouseBinding mb && mb.MouseAction == MouseAction.RightClick && mb.Command != null)
                    return true;
            }
            return false;
        }

        private static bool TryExecuteRightClickBinding(UIElement element)
        {
            foreach (InputBinding ib in element.InputBindings)
            {
                if (ib is MouseBinding mb && mb.MouseAction == MouseAction.RightClick && mb.Command != null)
                {
                    if (mb.Command.CanExecute(mb.CommandParameter))
                    {
                        mb.Command.Execute(mb.CommandParameter);
                    }
                    return true;
                }
            }
            return false;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS
        {
            public int Left;
            public int Right;
            public int Top;
            public int Bottom;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [StructLayout(LayoutKind.Sequential)]
        private struct TRACKMOUSEEVENT
        {
            public uint cbSize;
            public uint dwFlags;
            public IntPtr hwndTrack;
            public uint dwHoverTime;
        }

        [DllImport("user32.dll")]
        private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);
    }
}
