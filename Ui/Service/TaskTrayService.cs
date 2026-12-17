using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using _1RM.Model;
using _1RM.Utils;
using _1RM.View;
using Shawn.Utils.Wpf;
using Shawn.Utils.Wpf.Controls;
using Stylet;
using Application = System.Windows.Application;
using Brushes = System.Windows.Media.Brushes;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using MouseButtons = System.Windows.Forms.MouseButtons;
using MouseEventArgs = System.Windows.Forms.MouseEventArgs;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace _1RM.Service
{
    public class TaskTrayService
    {
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TOOLWINDOW = 0x00000080;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint WM_NULL = 0x0000;
        private static readonly IntPtr HWND_TOPMOST = new(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) =>
            IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

        private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value) =>
            IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, value) : new IntPtr(SetWindowLong32(hWnd, nIndex, value.ToInt32()));

        ~TaskTrayService()
        {
            TaskTrayDispose();
        }

        #region TaskTray

        private System.Windows.Forms.NotifyIcon? _taskTrayIcon = null;
        private Window? _menuHostWindow = null;
        private ContextMenu? _contextMenu = null;

        public void TaskTrayInit()
        {
            Debug.Assert(Application.GetResourceStream(ResourceUriHelper.GetUriFromCurrentAssembly("LOGO.ico"))?.Stream != null);
#if DEBUG
            var icon = new System.Drawing.Icon(Application.GetResourceStream(ResourceUriHelper.GetUriFromCurrentAssembly("LOGO_D.ico")).Stream);
#else
            var icon = new System.Drawing.Icon(Application.GetResourceStream(ResourceUriHelper.GetUriFromCurrentAssembly("LOGO.ico")).Stream);
#endif
            Debug.Assert(icon != null);
            Execute.OnUIThreadSync(() =>
            {
                _taskTrayIcon ??= new System.Windows.Forms.NotifyIcon
                {
                    Text = Assert.APP_DISPLAY_NAME,
                    BalloonTipText = "",
                    Icon = icon,
                    Visible = true
                };
                _taskTrayIcon.ContextMenuStrip = null;
                _taskTrayIcon.Visible = false;
                ReloadTaskTrayContextMenu();
                GlobalEventHelper.OnLanguageChanged -= ReloadTaskTrayContextMenu;
                GlobalEventHelper.OnLanguageChanged += ReloadTaskTrayContextMenu;
                _taskTrayIcon.MouseClick -= TaskTrayIconOnMouseClick;
                _taskTrayIcon.MouseClick += TaskTrayIconOnMouseClick;
                _taskTrayIcon.MouseUp -= TaskTrayIconOnMouseUp;
                _taskTrayIcon.MouseUp += TaskTrayIconOnMouseUp;
                _taskTrayIcon.Visible = true;
            });
        }

        private void TaskTrayIconOnMouseClick(object? sender, MouseEventArgs e)
        {
            if (_taskTrayIcon?.Visible == true && e.Button == MouseButtons.Left)
            {
                CloseContextMenu();
                IoC.Get<MainWindowViewModel>()?.ShowMe();
            }
        }

        private void TaskTrayIconOnMouseUp(object? sender, MouseEventArgs e)
        {
            if (_taskTrayIcon?.Visible == true && e.Button == MouseButtons.Right)
            {
                ShowContextMenu();
            }
        }

        public void TaskTrayDispose()
        {
            // Unsubscribe from static events to prevent memory leaks
            GlobalEventHelper.OnLanguageChanged -= ReloadTaskTrayContextMenu;

            var menu = _contextMenu;
            _contextMenu = null;
            var host = _menuHostWindow;
            _menuHostWindow = null;
            if (menu != null || host != null)
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher is { HasShutdownStarted: false })
                {
                    void Cleanup()
                    {
                        try
                        {
                            if (menu != null)
                            {
                                menu.IsOpen = false;
                                menu.PlacementTarget = null;
                            }
                            host?.Close();
                        }
                        catch
                        {
                            // ignored during teardown
                        }
                    }

                    if (dispatcher.CheckAccess())
                        Cleanup();
                    else
                        dispatcher.BeginInvoke(Cleanup, DispatcherPriority.Send);
                }
            }

            if (_taskTrayIcon != null)
            {
                _taskTrayIcon.Visible = false;
                _taskTrayIcon.Dispose();
                _taskTrayIcon = null;
            }
        }

        public void ReloadTaskTrayContextMenu()
        {
            Execute.OnUIThreadSync(() =>
            {
                if (_taskTrayIcon == null) return;
                // Context menu is built fresh on each right-click so theme, language,
                // and recent sessions are always up to date; only refresh live if open.
                if (_contextMenu?.IsOpen == true)
                {
                    PopulateContextMenu(_contextMenu);
                }
            });

            // After startup and initializing our application and when closing our window and minimize the application to tray we free memory with the following line:
            try
            {
                Process.GetCurrentProcess().MinWorkingSet = Process.GetCurrentProcess().MinWorkingSet;
            }
            catch
            {
                // ignored
            }
        }

        internal void ShowContextMenu()
        {
            Execute.OnUIThreadSync(() =>
            {
                CloseContextMenu();

                var host = EnsureMenuHostWindow();
                if (!host.IsVisible)
                {
                    host.Show();
                }

                var hwnd = new WindowInteropHelper(host).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    if (GetCursorPos(out var pt))
                    {
                        // Position in physical pixels so multi-monitor mixed DPI works seamlessly
                        SetWindowPos(hwnd, HWND_TOPMOST, pt.X, pt.Y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
                    }
                    // KB135788: activate the hidden anchor so clicking outside or pressing Esc dismisses the menu
                    SetForegroundWindow(hwnd);
                }

                var menu = BuildContextMenu();
                menu.PlacementTarget = host;
                menu.Placement = PlacementMode.MousePoint;
                menu.StaysOpen = false;
                menu.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_contextMenu, menu))
                    {
                        _contextMenu = null;
                        if (_menuHostWindow?.IsVisible == true)
                        {
                            var h = new WindowInteropHelper(_menuHostWindow).Handle;
                            _menuHostWindow.Hide();
                            if (h != IntPtr.Zero)
                            {
                                PostMessage(h, WM_NULL, IntPtr.Zero, IntPtr.Zero);
                            }
                        }
                    }
                };
                _contextMenu = menu;
                menu.IsOpen = true;
            });
        }

        internal void CloseContextMenu()
        {
            var menu = _contextMenu;
            _contextMenu = null;
            if (menu != null)
            {
                menu.IsOpen = false;
                menu.PlacementTarget = null;
            }
            if (_menuHostWindow?.IsVisible == true)
            {
                _menuHostWindow.Hide();
            }
        }

        private Window EnsureMenuHostWindow()
        {
            if (_menuHostWindow != null)
                return _menuHostWindow;

            var host = new Window
            {
                Width = 0,
                Height = 0,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                Topmost = true,
                Left = -32000,
                Top = -32000,
            };
            host.SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(host).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    var ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
                    SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_TOOLWINDOW));
                }
            };
            host.Deactivated += (_, _) => CloseContextMenu();
            _menuHostWindow = host;
            return host;
        }

        internal ContextMenu BuildContextMenu()
        {
            var menu = new ContextMenu
            {
                MinWidth = 210,
                HasDropShadow = true,
            };
            if (Application.Current?.TryFindResource(typeof(ContextMenu)) is Style style)
            {
                menu.Style = style;
            }
            PopulateContextMenu(menu);
            return menu;
        }

        private void PopulateContextMenu(ContextMenu menu)
        {
            menu.Items.Clear();

            var general = IoC.Get<ConfigurationService>().General;
            if (general.ShowRecentlySessionInTray)
            {
                var recent = IoC.Get<GlobalData>().VmItemList
                    .OrderByDescending(x => x.LastConnectTime)
                    .Take(20)
                    .ToArray();
                foreach (var vm in recent)
                {
                    var text = vm.Server.DisplayName ?? "";
                    if (text.Length > 30)
                    {
                        text = text.Substring(0, 30) + "...";
                    }

                    var server = vm.Server;
                    var item = CreateMenuItem(text, BuildServerIcon(server.IconImg), () =>
                    {
                        GlobalEventHelper.OnRequestServerConnect?.Invoke(server, fromView: "Tray");
                    });
                    menu.Items.Add(item);
                }

                if (menu.Items.Count > 0)
                {
                    menu.Items.Add(new Separator());
                }

                menu.Items.Add(CreateMenuItem(
                    IoC.Translate("Hide recently used"),
                    BuildGlyphIcon("\uE81C"),
                    () =>
                    {
                        general.ShowRecentlySessionInTray = false;
                        IoC.Get<ConfigurationService>().Save();
                        ReloadTaskTrayContextMenu();
                    }));
            }
            else
            {
                menu.Items.Add(CreateMenuItem(
                    IoC.Translate("Show recently used here"),
                    BuildGlyphIcon("\uE81C"),
                    () =>
                    {
                        general.ShowRecentlySessionInTray = true;
                        IoC.Get<ConfigurationService>().Save();
                        ReloadTaskTrayContextMenu();
                    }));
            }

            menu.Items.Add(CreateMenuItem(
                IoC.Translate("Reset main window location"),
                BuildGlyphIcon("\uE73F"),
                () => IoC.Get<MainWindowView>().ResetLocation()));

            menu.Items.Add(CreateMenuItem(
                IoC.Translate("about_page_feedback"),
                BuildGlyphIcon("\uED15"),
                () => HyperlinkHelper.OpenUriBySystem("https://github.com/1Remote/1Remote/issues")));

            menu.Items.Add(CreateMenuItem(
                IoC.Translate("About"),
                BuildGlyphIcon("\uE946"),
                () =>
                {
                    var mainVm = IoC.Get<MainWindowViewModel>();
                    mainVm.ShowMe(true);
                    mainVm.CmdGoAboutPage.Execute();
                }));

            menu.Items.Add(new Separator());

            menu.Items.Add(CreateMenuItem(
                IoC.Translate("Exit"),
                BuildGlyphIcon("\uE7E8"),
                () =>
                {
                    TaskTrayDispose();
                    App.Close();
                }));
        }

        private static MenuItem CreateMenuItem(string header, object? icon, Action onClick)
        {
            // Double underscores so WPF MenuItem does not treat '_' in server names as an access-key mnemonic
            var item = new MenuItem
            {
                Header = header.Replace("_", "__"),
                Icon = icon,
            };
            item.Click += (_, _) => onClick();
            return item;
        }

        private static TextBlock BuildGlyphIcon(string glyph)
        {
            var tb = new TextBlock
            {
                Text = glyph,
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "FluentIconFontFamily");
            return tb;
        }

        private static Image? BuildServerIcon(ImageSource? iconImg)
        {
            if (iconImg == null) return null;
            var img = new Image
            {
                Source = iconImg,
                Width = 16,
                Height = 16,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }

        #endregion
    }
}
