// Native Windows WPF floating popover for WB2API Usage.
// Optimized for instant (<16ms) open and silky-smooth 60-120fps fade+slide animations:
// - Runs pre-warmed in background (zero CLR/WPF cold-start delay on click)
// - Renders updated state while hidden before measuring & positioning (zero layout jump)
// - Uses temporary BitmapCache during transitions so DropShadowEffect never software-blurs per frame
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Account = System.Collections.Generic.Dictionary<string, object>;

namespace Wb2ApiPopup
{
    public static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        public const int WH_MOUSE_LL = 14;
        public const int WM_LBUTTONDOWN = 0x0201;
        public const int WM_RBUTTONDOWN = 0x0204;
        public const int WM_MBUTTONDOWN = 0x0207;
        public const int WM_XBUTTONDOWN = 0x020B;

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        // Non-blocking foreground activation (never calls AttachThreadInput, which
        // could deadlock the UI thread and starve WH_MOUSE_LL if another app hangs).
        public static void TryBringToFront(IntPtr ownHwnd)
        {
            if (ownHwnd == IntPtr.Zero) return;
            BringWindowToTop(ownHwnd);
            SetForegroundWindow(ownHwnd);
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
        [DllImport("gdi32.dll")]
        private static extern uint GetPixel(IntPtr dc, int x, int y);

        // Sample the status bar before the popup takes focus. A majority vote
        // ignores occasional text, separators and icons in custom Orca themes.
        public static bool? StatusBarIsDark(IntPtr hwnd, double scale)
        {
            RECT client;
            if (hwnd == IntPtr.Zero || !GetClientRect(hwnd, out client)) return null;
            int y = client.Bottom - (int)Math.Round(5 * scale);
            if (y < 0 || client.Right < 20) return null;
            var origin = new POINT();
            if (!ClientToScreen(hwnd, ref origin)) return null;
            IntPtr dc = GetDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return null;
            int votes = 0;
            try
            {
                for (int i = 1; i <= 7; i++)
                {
                    uint rgb = GetPixel(dc, origin.X + client.Right * i / 8, origin.Y + y);
                    if (rgb == 0xffffffff) continue;
                    uint brightness = 299 * (rgb & 255) + 587 * ((rgb >> 8) & 255) + 114 * ((rgb >> 16) & 255);
                    votes += brightness < 128000 ? 1 : -1;
                }
            }
            finally { ReleaseDC(IntPtr.Zero, dc); }
            if (votes == 0) return null;
            return votes > 0;
        }

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        public static bool TryGetVisibleWindowRect(IntPtr hwnd, out RECT rect)
        {
            rect = new RECT();
            if (hwnd == IntPtr.Zero) return false;
            // DWMWA_EXTENDED_FRAME_BOUNDS = 9 (excludes invisible Windows shadow border)
            int hr = DwmGetWindowAttribute(hwnd, 9, out rect, Marshal.SizeOf(typeof(RECT)));
            if (hr == 0 && rect.Right > rect.Left && rect.Bottom > rect.Top)
            {
                return true;
            }
            return GetWindowRect(hwnd, out rect) && rect.Right > rect.Left && rect.Bottom > rect.Top;
        }
    }

    public class ThemePalette
    {
        public Brush CardBg;
        public Brush CardBorder;
        public Brush Divider;
        public Brush RowHover;
        public Brush TextPrimary;
        public Brush TextSecondary;
        public Brush TextMuted;
        public Brush TrackBg;
        public Brush FillGood;
        public Brush FillWarn;
        public Brush FillDanger;
        public Brush InputBg;
        public Brush InputBorder;
        public Brush PrimaryBtnBg;
        public Brush PrimaryBtnFg;
        public Brush DetailBg;

        public static ThemePalette Create(bool dark)
        {
            Func<string, SolidColorBrush> B = (hex) =>
            {
                var c = (Color)ColorConverter.ConvertFromString(hex);
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            };

            if (dark)
            {
                return new ThemePalette
                {
                    CardBg = B("#18191C"),
                    CardBorder = B("#2B2D32"),
                    Divider = B("#26282D"),
                    RowHover = B("#22242A"),
                    TextPrimary = B("#F3F4F6"),
                    TextSecondary = B("#D1D5DB"),
                    TextMuted = B("#8B909A"),
                    TrackBg = B("#2D3038"),
                    FillGood = B("#16C784"),
                    FillWarn = B("#F59E0B"),
                    FillDanger = B("#EF4444"),
                    InputBg = B("#121316"),
                    InputBorder = B("#32353E"),
                    PrimaryBtnBg = B("#E5E7EB"),
                    PrimaryBtnFg = B("#111827"),
                    DetailBg = B("#121316")
                };
            }

            return new ThemePalette
            {
                CardBg = B("#FFFFFF"),
                CardBorder = B("#E5E7EB"),
                Divider = B("#ECEEF2"),
                RowHover = B("#F5F6F8"),
                TextPrimary = B("#111827"),
                TextSecondary = B("#374151"),
                TextMuted = B("#6B7280"),
                TrackBg = B("#E5E7EB"),
                FillGood = B("#10B981"),
                FillWarn = B("#F59E0B"),
                FillDanger = B("#EF4444"),
                InputBg = B("#F9FAFB"),
                InputBorder = B("#D1D5DB"),
                PrimaryBtnBg = B("#111827"),
                PrimaryBtnFg = B("#FFFFFF"),
                DetailBg = B("#F9FAFB")
            };
        }

        public static bool DetectSystemDark()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        var val = key.GetValue("AppsUseLightTheme");
                        if (val is int) return ((int)val) == 0;
                    }
                }
            }
            catch { }
            return false;
        }
    }

    public class PopupWindow : Window
    {
        private readonly string _apiBase;
        private readonly string _nonce;
        private readonly bool _resident;
        private ThemePalette _theme;
        private bool _isDark;
        private string _themeMode;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();

        private readonly Border _outerHost;
        private readonly Border _card;
        private readonly TranslateTransform _slideTransform = new TranslateTransform(0, 0);
        private readonly StackPanel _contentHost = new StackPanel();
        private readonly BitmapCache _animCache = new BitmapCache { EnableClearType = true, SnapsToDevicePixels = true };

        private Dictionary<string, object> _state;
        private bool _isBusy;
        private bool _isShown;
        private bool _isAnimatingOut;
        private bool _configExpanded;
        private TextBlock _updatedText;
        private readonly ScrollViewer _metricsScroll = new ScrollViewer
        {
            MaxHeight = 460,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        private string _inlineNotice;
        private bool _inlineNoticeIsError;
        private double _pinnedLeftDip = double.NaN;
        private double _pinnedBottomDip = double.NaN;
        private Rect _hostWorkArea;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _lastShowMs = -10000;
        private long _lastHideMs = -10000;
        private int _reopenGuardMs = 260;

        // Global low-level mouse hook active ONLY while the popover is shown,
        // guaranteeing immediate click-outside dismissal even if Windows foreground
        // lock prevented Activate() from taking focus.
        private IntPtr _mouseHookId = IntPtr.Zero;
        private NativeMethods.LowLevelMouseProc _mouseHookProc;
        private NativeMethods.RECT _cardScreenRectPx;
        private bool _hasCardScreenRect;
        private NativeMethods.RECT _hostStatusBarRectPx;
        private bool _hasHostStatusBarRect;

        private TextBox _endpointBox;
        private PasswordBox _tokenBox;
        private TextBlock _countdownText;
        private DispatcherTimer _tickTimer;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();

        public PopupWindow(string apiBase, string nonce, string themeMode, bool resident, bool showImmediately)
        {
            _apiBase = apiBase.TrimEnd('/');
            _nonce = nonce;
            _resident = resident;
            _themeMode = string.IsNullOrEmpty(themeMode) ? "light" : themeMode;
            _isDark = ResolveDark(_themeMode);
            _theme = ThemePalette.Create(_isDark);

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI, PingFang SC, sans-serif");
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            _card = new Border
            {
                Width = 408,
                Background = _theme.CardBg,
                BorderBrush = _theme.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Effect = new DropShadowEffect
                {
                    BlurRadius = 20,
                    ShadowDepth = 5,
                    Direction = 270,
                    Opacity = _isDark ? 0.42 : 0.14,
                    Color = Colors.Black
                },
                Child = _contentHost
            };

            _outerHost = new Border
            {
                Padding = new Thickness(14),
                Background = Brushes.Transparent,
                RenderTransform = _slideTransform,
                Opacity = 0,
                Child = _card
            };

            Content = _outerHost;

            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) HideSmooth();
            };

            Deactivated += (s, e) =>
            {
                if (_isShown && !_isAnimatingOut)
                {
                    _reopenGuardMs = 320;
                    HideSmooth();
                }
            };

            LocationChanged += (s, e) => UpdateCardScreenRect();
            SizeChanged += (s, e) => UpdateCardScreenRect();

            Closed += (s, e) =>
            {
                UninstallMouseHook();
                _cts.Cancel();
                if (_tickTimer != null) _tickTimer.Stop();
            };

            // Pre-warm silently off-screen on startup so the very first click is instant.
            Left = -32000;
            Top = -32000;
            Opacity = 0;

            Loaded += async (s, e) =>
            {
                _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _tickTimer.Tick += (ts, te) => UpdateCountdownLabel();

                await FetchInitialStateAsync();
                Render();
                UpdateLayout();

                if (showImmediately)
                {
                    ShowAtCursorSmooth();
                }
                else
                {
                    Hide();
                    Opacity = 1;
                }

                if (_resident)
                {
                    StartEventLoop();
                }
            };
        }

        private bool? _orcaDark;

        private bool ResolveDark(string mode)
        {
            if (mode == "orca") return _orcaDark ?? ThemePalette.DetectSystemDark();
            if (mode == "dark") return true;
            if (mode == "auto") return ThemePalette.DetectSystemDark();
            return false;
        }

        private void ApplyThemeIfChanged(string mode)
        {
            if (string.IsNullOrEmpty(mode)) return;
            bool nextDark = ResolveDark(mode);
            if (nextDark == _isDark && mode == _themeMode) return;
            _themeMode = mode;
            _isDark = nextDark;
            _theme = ThemePalette.Create(_isDark);
            _card.Background = _theme.CardBg;
            _card.BorderBrush = _theme.CardBorder;
            var shadow = _card.Effect as DropShadowEffect;
            if (shadow != null) shadow.Opacity = _isDark ? 0.42 : 0.14;
        }

        private void StartEventLoop()
        {
            Task.Run(() =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    try
                    {
                        var req = (HttpWebRequest)WebRequest.Create(_apiBase + "/events");
                        req.Method = "GET";
                        req.Headers["X-Nonce"] = _nonce;
                        req.ReadWriteTimeout = Timeout.Infinite;
                        req.Timeout = 10000;

                        using (var resp = (HttpWebResponse)req.GetResponse())
                        using (var stream = resp.GetResponseStream())
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            string line;
                            while (!_cts.IsCancellationRequested && (line = reader.ReadLine()) != null)
                            {
                                line = line.Trim();
                                if (line.Length == 0 || line.StartsWith(":")) continue;
                                HandleIncomingEventLine(line);
                            }
                        }
                    }
                    catch
                    {
                        // If worker stopped and closed server, exit cleanly after brief retry
                        Thread.Sleep(400);
                        if (!PingServer())
                        {
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                try { Application.Current.Shutdown(); } catch { }
                            }));
                            return;
                        }
                    }
                }
            });
        }

        private bool PingServer()
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(_apiBase + "/ping");
                req.Method = "GET";
                req.Headers["X-Nonce"] = _nonce;
                req.Timeout = 1500;
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    return resp.StatusCode == HttpStatusCode.OK;
                }
            }
            catch
            {
                return false;
            }
        }

        private void HandleIncomingEventLine(string line)
        {
            try
            {
                var msg = _json.Deserialize<Dictionary<string, object>>(line);
                if (msg == null) return;
                var type = GetStr(msg, "type");
                var stateObj = GetDict(msg, "state");

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (type == "quit")
                    {
                        Application.Current.Shutdown();
                        return;
                    }
                    if (stateObj != null)
                    {
                        ApplyStateObject(stateObj);
                    }
                    if (type == "toggle")
                    {
                        // Guard against click-on-status-bar closing via mouse hook / Deactivated earlier
                        long nowMs = _clock.ElapsedMilliseconds;
                        if (_isShown && !_isAnimatingOut)
                        {
                            HideSmooth();
                        }
                        else if (nowMs - _lastHideMs < _reopenGuardMs)
                        {
                            // User clicked the status bar item to close it, and outside-click / Deactivated already hid it
                            return;
                        }
                        else
                        {
                            ShowAtCursorSmooth();
                        }
                    }
                    else if (type == "state" && _isShown && !_configExpanded)
                    {
                        Render();
                        AnchorAboveStoredPoint();
                    }
                }));
            }
            catch { }
        }

        private void ApplyStateObject(Dictionary<string, object> parsed)
        {
            _state = parsed;
            ApplyThemeIfChanged(GetStr(_state, "popupTheme"));
            if (GetStr(_state, "status") == "unconfigured")
            {
                _configExpanded = true;
            }
            _inlineNotice = null;
            _inlineNoticeIsError = false;
        }

        private async Task FetchInitialStateAsync()
        {
            try
            {
                var responseText = await Task.Run(() => SendHttp("/state", "GET", null));
                var parsed = _json.Deserialize<Dictionary<string, object>>(responseText);
                if (parsed != null) ApplyStateObject(parsed);
            }
            catch { }
        }

        private void CaptureHostAnchor()
        {
            var src = PresentationSource.FromVisual(this);
            double dpiX = 1.0, dpiY = 1.0;
            if (src != null && src.CompositionTarget != null)
            {
                dpiX = src.CompositionTarget.TransformToDevice.M11;
                dpiY = src.CompositionTarget.TransformToDevice.M22;
            }

            IntPtr ownHwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == ownHwnd && !double.IsNaN(_pinnedLeftDip))
            {
                return;
            }
            NativeMethods.RECT rect = new NativeMethods.RECT();
            bool hasHost = fg != ownHwnd && NativeMethods.TryGetVisibleWindowRect(fg, out rect);
            var screen = hasHost
                ? System.Windows.Forms.Screen.FromHandle(fg)
                : System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
            // Keep both the anchor and its bounds in the same WPF coordinate space.
            var bounds = screen.WorkingArea;
            _hostWorkArea = new Rect(bounds.Left / dpiX, bounds.Top / dpiY,
                                     bounds.Width / dpiX, bounds.Height / dpiY);
            if (hasHost)
            {
                if (_themeMode == "orca")
                {
                    _orcaDark = NativeMethods.StatusBarIsDark(fg, dpiY);
                    ApplyThemeIfChanged(_themeMode);
                }
                int barHeightPx = Math.Max(28, (int)Math.Round(36 * dpiY));
                _hostStatusBarRectPx = new NativeMethods.RECT
                {
                    Left = rect.Left,
                    Top = rect.Bottom - barHeightPx,
                    Right = rect.Right,
                    Bottom = rect.Bottom + 8
                };
                _hasHostStatusBarRect = true;

                double winLeft = rect.Left / dpiX;
                double winBottom = rect.Bottom / dpiY;
                // _outerHost has 14px shadow padding: card left sits 8px inside Orca's left edge,
                // card bottom sits 8px above Orca's 24px bottom status bar.
                _pinnedLeftDip = winLeft + 8 - 14;
                _pinnedBottomDip = winBottom - 24 - 8 + 14;
            }
            else
            {
                _hasHostStatusBarRect = false;
                _pinnedLeftDip = _hostWorkArea.Left + 8 - 14;
                _pinnedBottomDip = _hostWorkArea.Bottom - 24 - 8 + 14;
            }
        }

        private void UpdateCardScreenRect()
        {
            try
            {
                if (!IsVisible || ActualWidth <= 28 || ActualHeight <= 28)
                {
                    return;
                }
                // Compute against the Window (not _card) so _slideTransform's enter/exit
                // animation never shifts the hit-test rectangle by 8px.
                const double pad = 14.0;
                Point tl = PointToScreen(new Point(pad, pad));
                Point br = PointToScreen(new Point(ActualWidth - pad, ActualHeight - pad));
                _cardScreenRectPx = new NativeMethods.RECT
                {
                    Left = (int)Math.Floor(tl.X),
                    Top = (int)Math.Floor(tl.Y),
                    Right = (int)Math.Ceiling(br.X),
                    Bottom = (int)Math.Ceiling(br.Y)
                };
                _hasCardScreenRect = _cardScreenRectPx.Right > _cardScreenRectPx.Left &&
                                     _cardScreenRectPx.Bottom > _cardScreenRectPx.Top;
            }
            catch
            {
                try
                {
                    IntPtr ownHwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                    NativeMethods.RECT wr;
                    if (ownHwnd != IntPtr.Zero && NativeMethods.GetWindowRect(ownHwnd, out wr))
                    {
                        _cardScreenRectPx = new NativeMethods.RECT
                        {
                            Left = wr.Left + 14,
                            Top = wr.Top + 14,
                            Right = wr.Right - 14,
                            Bottom = wr.Bottom - 14
                        };
                        _hasCardScreenRect = _cardScreenRectPx.Right > _cardScreenRectPx.Left &&
                                             _cardScreenRectPx.Bottom > _cardScreenRectPx.Top;
                    }
                }
                catch { }
            }
        }

        private static bool PointInRect(NativeMethods.POINT pt, NativeMethods.RECT r)
        {
            return pt.X >= r.Left && pt.X <= r.Right && pt.Y >= r.Top && pt.Y <= r.Bottom;
        }

        private void InstallMouseHook()
        {
            if (_mouseHookId != IntPtr.Zero) return;
            try
            {
                if (_mouseHookProc == null)
                {
                    _mouseHookProc = MouseHookCallback;
                }
                IntPtr hMod = IntPtr.Zero;
                using (var curProc = Process.GetCurrentProcess())
                using (var curMod = curProc.MainModule)
                {
                    if (curMod != null)
                    {
                        hMod = NativeMethods.GetModuleHandle(curMod.ModuleName);
                    }
                }
                _mouseHookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseHookProc, hMod, 0);
            }
            catch
            {
                _mouseHookId = IntPtr.Zero;
            }
        }

        private void UninstallMouseHook()
        {
            if (_mouseHookId == IntPtr.Zero) return;
            try
            {
                NativeMethods.UnhookWindowsHookEx(_mouseHookId);
            }
            catch { }
            _mouseHookId = IntPtr.Zero;
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _isShown && !_isAnimatingOut && _hasCardScreenRect)
            {
                int msg = wParam.ToInt32();
                if (msg == NativeMethods.WM_LBUTTONDOWN ||
                    msg == NativeMethods.WM_RBUTTONDOWN ||
                    msg == NativeMethods.WM_MBUTTONDOWN ||
                    msg == NativeMethods.WM_XBUTTONDOWN)
                {
                    long elapsed = _clock.ElapsedMilliseconds - _lastShowMs;
                    if (elapsed >= 120)
                    {
                        // Use GetCursorPos so cursor coordinates share this process's exact
                        // DPI-awareness space with PointToScreen / GetWindowRect on mixed-DPI monitors.
                        NativeMethods.POINT pt;
                        if (!NativeMethods.GetCursorPos(out pt))
                        {
                            var info = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));
                            pt = info.pt;
                        }
                        if (!PointInRect(pt, _cardScreenRectPx))
                        {
                            bool inStatusBar = _hasHostStatusBarRect && PointInRect(pt, _hostStatusBarRectPx);
                            int guardMs = inStatusBar ? 750 : 160;
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (_isShown && !_isAnimatingOut)
                                {
                                    _reopenGuardMs = guardMs;
                                    HideSmooth();
                                }
                            }));
                        }
                    }
                }
            }
            return NativeMethods.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
        }

        private void ShowAtCursorSmooth()
        {
            CaptureHostAnchor();

            _isAnimatingOut = false;
            _outerHost.BeginAnimation(OpacityProperty, null);
            _slideTransform.BeginAnimation(TranslateTransform.YProperty, null);

            Render();

            // Prepare invisible before measuring final height so there is ZERO jump
            Opacity = 1;
            _outerHost.Opacity = 0;
            _slideTransform.Y = 8;
            _outerHost.CacheMode = _animCache;

            if (!IsVisible) Show();
            UpdateLayout();
            AnchorAboveStoredPoint();
            UpdateCardScreenRect();

            _isShown = true;
            _lastShowMs = _clock.ElapsedMilliseconds;
            if (_tickTimer != null) _tickTimer.Start();

            IntPtr ownHwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            NativeMethods.TryBringToFront(ownHwnd);
            Activate();
            Focus();
            InstallMouseHook();

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(140);

            var fadeIn = new DoubleAnimation(0, 1, dur) { EasingFunction = ease };
            var slideIn = new DoubleAnimation(8, 0, dur) { EasingFunction = ease };
            fadeIn.Completed += (s, e) =>
            {
                if (_isShown && !_isAnimatingOut)
                {
                    _outerHost.CacheMode = null; // Crisp native ClearType text at rest
                    UpdateCardScreenRect();
                }
            };

            _outerHost.BeginAnimation(OpacityProperty, fadeIn);
            _slideTransform.BeginAnimation(TranslateTransform.YProperty, slideIn);
        }

        private void HideSmooth()
        {
            if (!_isShown || _isAnimatingOut) return;
            _isAnimatingOut = true;
            _isShown = false;
            _lastHideMs = _clock.ElapsedMilliseconds;
            UninstallMouseHook();
            if (_tickTimer != null) _tickTimer.Stop();

            _outerHost.CacheMode = _animCache;
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var dur = TimeSpan.FromMilliseconds(95);

            var fadeOut = new DoubleAnimation(_outerHost.Opacity, 0, dur) { EasingFunction = ease };
            var slideOut = new DoubleAnimation(_slideTransform.Y, 5, dur) { EasingFunction = ease };
            fadeOut.Completed += (s, e) =>
            {
                _isAnimatingOut = false;
                _outerHost.CacheMode = null;
                if (!_isShown)
                {
                    if (_resident)
                    {
                        Hide();
                    }
                    else
                    {
                        Close();
                    }
                }
            };

            _outerHost.BeginAnimation(OpacityProperty, fadeOut);
            _slideTransform.BeginAnimation(TranslateTransform.YProperty, slideOut);
        }

        private void AnchorAboveStoredPoint()
        {
            var work = _hostWorkArea;
            double w = ActualWidth > 0 ? ActualWidth : _card.Width + _outerHost.Padding.Left + _outerHost.Padding.Right;
            double h = ActualHeight > 0 ? ActualHeight : 230;

            double left = double.IsNaN(_pinnedLeftDip) ? (work.Left + 8 - 14) : _pinnedLeftDip;
            double bottom = double.IsNaN(_pinnedBottomDip) ? (work.Bottom - 24 - 8 + 14) : _pinnedBottomDip;

            if (left + w > work.Right + 10) left = work.Right - w + 10;
            if (left < work.Left - 10) left = work.Left - 10;

            double top = bottom - h;
            if (top < work.Top - 10) top = work.Top - 10;
            if (top + h > work.Bottom + 10) top = work.Bottom - h + 10;

            Left = Math.Round(left);
            Top = Math.Round(top);
            UpdateCardScreenRect();
        }

        private async Task LoadStateAsync(string path, string method, object payload)
        {
            if (_isBusy) return;
            _isBusy = true;
            Render();
            try
            {
                var bodyJson = payload != null ? _json.Serialize(payload) : null;
                var responseText = await Task.Run(() => SendHttp(path, method, bodyJson));
                var parsed = _json.Deserialize<Dictionary<string, object>>(responseText);
                if (parsed != null) ApplyStateObject(parsed);
            }
            catch (Exception ex)
            {
                _inlineNotice = ex.Message;
                _inlineNoticeIsError = true;
            }
            finally
            {
                _isBusy = false;
                Render();
                UpdateLayout();
                if (_isShown) AnchorAboveStoredPoint();
            }
        }

        private string SendHttp(string path, string method, string jsonBody)
        {
            var req = (HttpWebRequest)WebRequest.Create(_apiBase + path);
            req.Method = method;
            req.Timeout = 12000;
            req.ReadWriteTimeout = 12000;
            req.Headers["X-Nonce"] = _nonce;
            req.Accept = "application/json";

            if (jsonBody != null)
            {
                var bytes = Encoding.UTF8.GetBytes(jsonBody);
                req.ContentType = "application/json; charset=utf-8";
                req.ContentLength = bytes.Length;
                using (var s = req.GetRequestStream())
                {
                    s.Write(bytes, 0, bytes.Length);
                }
            }
            else if (method == "POST")
            {
                req.ContentLength = 0;
            }

            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
            catch (WebException wex)
            {
                if (wex.Response != null)
                {
                    using (var reader = new StreamReader(wex.Response.GetResponseStream(), Encoding.UTF8))
                    {
                        var errText = reader.ReadToEnd();
                        try
                        {
                            var errObj = _json.Deserialize<Dictionary<string, object>>(errText);
                            var msg = GetStr(errObj, "error");
                            if (!string.IsNullOrEmpty(msg)) throw new Exception(msg);
                        }
                        catch (Exception inner)
                        {
                            if (!(inner is ArgumentException)) throw;
                        }
                        throw new Exception("请求失败: " + errText);
                    }
                }
                throw new Exception("无法连接本地插件服务: " + wex.Message);
            }
        }

        private void Render()
        {
            _contentHost.Children.Clear();

            var status = GetStr(_state, "status");
            var displayMode = GetStr(_state, "displayMode");
            if (string.IsNullOrEmpty(displayMode)) displayMode = "remaining";
            var hasToken = GetBool(_state, "hasToken");
            _countdownText = null;
            var snap = status == "unconfigured" ? null : GetDict(_state, "snapshot");
            var errMsg = GetStr(_state, "error");
            var sourceHost = snap != null ? GetStr(snap, "source") : "";
            if (string.IsNullOrEmpty(sourceHost)) sourceHost = "WB2API 号池";

            _contentHost.Children.Add(BuildHeader(hasToken));
            _contentHost.Children.Add(BuildDivider());

            if (_state == null || (status == "loading" && snap == null))
            {
                _contentHost.Children.Add(BuildMutedMessage("正在加载 WB2API 额度..."));
            }
            else if (snap != null)
            {
                var summary = GetDict(snap, "summary");
                var accounts = GetList(snap, "accounts").OfType<Account>().ToList();
                _metricsScroll.Content = BuildHome(sourceHost, accounts, summary, displayMode == "used");
                _contentHost.Children.Add(_metricsScroll);

                if (!string.IsNullOrEmpty(errMsg))
                {
                    _contentHost.Children.Add(BuildAlertBanner("最近刷新失败（显示缓存）：" + errMsg, false));
                }
            }
            else if (status == "unconfigured")
            {
                _contentHost.Children.Add(BuildMutedMessage("尚未配置只读 Token，请在下方粘贴后保存。"));
            }
            else
            {
                _contentHost.Children.Add(BuildAlertBanner(string.IsNullOrEmpty(errMsg) ? "暂时无法获取额度" : errMsg, true));
            }

            if (!string.IsNullOrEmpty(_inlineNotice))
            {
                _contentHost.Children.Add(BuildAlertBanner(_inlineNotice, _inlineNoticeIsError));
            }

            _contentHost.Children.Add(BuildDivider());

            UpdateCountdownLabel();
            _contentHost.Children.Add(BuildActionRow(_configExpanded ? "收起接口与 Token 配置" : "管理接口与 Token...", () =>
            {
                _configExpanded = !_configExpanded;
                Render();
                UpdateLayout();
                if (_isShown) AnchorAboveStoredPoint();
            }, isBottom: !_configExpanded));

            if (_configExpanded)
            {
                _contentHost.Children.Add(BuildDivider());
                _contentHost.Children.Add(BuildConfigSection(hasToken));
            }
        }

        private TextBlock Label(string text, double size, Brush color, bool bold = false)
        {
            return new TextBlock {
                Text = text, FontSize = size, Foreground = color,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
            };
        }

        private static Grid Line(UIElement left, UIElement right)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(right, 1);
            grid.Children.Add(left);
            grid.Children.Add(right);
            return grid;
        }

        private UIElement BuildHeader(bool hasToken)
        {
            var brand = new StackPanel { Orientation = Orientation.Horizontal };
            var wb = Label("WB", 10, Brushes.White, true);
            wb.HorizontalAlignment = HorizontalAlignment.Center;
            brand.Children.Add(new Border {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, 0, 8, 0), Child = wb,
                Background = new LinearGradientBrush(Color.FromRgb(99,102,241), Color.FromRgb(6,182,212), 45)
            });
            brand.Children.Add(Label("WB2API", 14, _theme.TextPrimary, true));
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            _updatedText = Label("", 11.5, _theme.TextMuted);
            _updatedText.Margin = new Thickness(0, 0, 8, 0);
            right.Children.Add(_updatedText);
            var refresh = MakeIconButton("M14,8 A6,6 0 1,1 12,3.5 L14,5 M14,1 V5 H10",
                _isBusy ? "刷新中..." : "刷新额度", async () => await LoadStateAsync("/refresh", "POST", null));
            refresh.IsEnabled = hasToken && !_isBusy;
            refresh.Opacity = refresh.IsEnabled ? 1 : .45;
            right.Children.Add(refresh);
            var header = Line(brand, right);
            header.Margin = new Thickness(16, 13, 16, 13);
            return header;
        }

        private static double NowMs()
        {
            return (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        // Never display free-form reset text, which can contain private account labels.
        private static string Expiry(IEnumerable<Account> accounts)
        {
            double minutes = double.PositiveInfinity, now = NowMs();
            foreach (var a in accounts)
            {
                double at = GetDouble(a, "resetAt");
                if (at > 0)
                {
                    if (at < 1e12) at *= 1000;
                    minutes = Math.Min(minutes, Math.Max(0, Math.Ceiling((at - now) / 60000)));
                    continue;
                }
                var m = System.Text.RegularExpressions.Regex.Match(GetStr(a, "resetText"),
                    @"(?:(\d+)\s*天\s*)?(?:(\d+)\s*小时\s*)?(?:(\d+)\s*分(?:钟)?\s*)?(?:后|过期|到期)");
                if (!m.Success || !(m.Groups[1].Success || m.Groups[2].Success || m.Groups[3].Success)) continue;
                double days, hours, mins;
                double.TryParse(m.Groups[1].Value, out days);
                double.TryParse(m.Groups[2].Value, out hours);
                double.TryParse(m.Groups[3].Value, out mins);
                minutes = Math.Min(minutes, days * 1440 + hours * 60 + mins);
            }
            if (double.IsInfinity(minutes)) return "";
            if (minutes == 0) return " · 已过期";
            double d = Math.Floor(minutes / 1440), h = Math.Floor(minutes / 60) % 24;
            return " · " + (d > 0 ? d + "天" + (h > 0 ? " " + h + "小时" : "")
                : h > 0 ? h + "小时" : minutes + "分钟") + "后过期";
        }

        private void AddMetric(StackPanel body, string title, string detail, double percent, Brush color)
        {
            percent = Math.Max(0, Math.Min(100, percent));
            var pct = Label(Math.Floor(percent + .5) + "%", 13, _theme.TextPrimary, true);
            System.Windows.Documents.Typography.SetNumeralAlignment(pct, FontNumeralAlignment.Tabular);
            pct.Margin = new Thickness(8, 0, 0, 0);
            var caption = new DockPanel();
            var name = Label(title, 13, _theme.TextPrimary, true);
            name.MaxWidth = 187;
            caption.Children.Add(name);
            caption.Children.Add(Label(" · " + detail, 12, _theme.TextMuted));
            var row = Line(caption, pct);
            row.Height = 18;
            row.Margin = new Thickness(0, 14, 0, 6);
            body.Children.Add(row);

            var track = new Grid { Height = 6 };
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(percent, GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - percent, GridUnitType.Star) });
            var bg = new Border { Background = _theme.TrackBg, CornerRadius = new CornerRadius(3) };
            Grid.SetColumnSpan(bg, 2);
            track.Children.Add(bg);
            if (percent > 0) track.Children.Add(new Border { Background = color, CornerRadius = new CornerRadius(3) });
            body.Children.Add(track);
        }

        private void AddQuota(StackPanel body, string title, bool used, double amount, double total,
            double pct, double remainingPct, string expiry)
        {
            var warning = GetDouble(_state, "warningThresholdPercent");
            if (warning <= 0) warning = 20;
            var color = remainingPct <= 10 ? _theme.FillDanger : remainingPct <= warning ? _theme.FillWarn : _theme.FillGood;
            var detail = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{0} {1:N0} / {2:N0}", used ? "已用" : "剩", amount, total);
            AddMetric(body, title, detail + expiry, pct, color);
        }

        private UIElement BuildHome(string host, List<Account> accounts, Account summary, bool used)
        {
            var body = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
            var mode = new StackPanel { Orientation = Orientation.Horizontal };
            mode.Children.Add(Label(used ? "已用" : "剩余", 12, _theme.TextSecondary));
            mode.Children.Add(MakeVectorIcon("M1,5 L4,2 L7,5 M4,2 V12 M7,9 L10,12 L13,9 M10,12 V2",
                14, _theme.TextSecondary, new Thickness(6, 0, 0, 0)));
            var toggle = new Border {
                Child = mode, Height = 26, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(9, 0, 9, 0),
                BorderThickness = new Thickness(1), BorderBrush = _theme.InputBorder, Background = _theme.InputBg,
                CornerRadius = new CornerRadius(13), Cursor = Cursors.Hand, IsEnabled = !_isBusy,
                ToolTip = "切换剩余或已用额度"
            };
            toggle.MouseEnter += (s,e) => toggle.Background = _theme.RowHover;
            toggle.MouseLeave += (s,e) => toggle.Background = _theme.InputBg;
            toggle.MouseLeftButtonUp += async (s,e) => await LoadStateAsync("/toggle-mode", "POST", null);
            body.Children.Add(Line(Label(host, 14, _theme.TextPrimary, true), toggle));

            var domains = accounts.GroupBy(a => GetStr(a, "domain").Trim().ToLowerInvariant())
                .Where(g => g.Key.Length > 0)
                .OrderBy(g => g.Key == "cn" ? 0 : g.Key == "global" || g.Key == "intl" ? 1 : 2)
                .ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
            var key = used ? "used" : "remaining";
            AddQuota(body, "全部额度", used, GetDouble(summary, key), GetDouble(summary, "total"),
                GetDouble(summary, key + "Percent"), GetDouble(summary, "remainingPercent"),
                domains.Count > 1 ? "" : Expiry(accounts));
            if (domains.Count > 1)
            {
                foreach (var g in domains)
                {
                    var title = g.Key == "cn" ? "国内区 · CN" : g.Key == "global" ? "国际区 · Global"
                        : g.Key == "intl" ? "国际区 · INTL" : g.Key.ToUpperInvariant();
                    double quota = g.Sum(a => GetDouble(a, "total")), amount = g.Sum(a => GetDouble(a, key));
                    AddQuota(body, title, used, amount, quota, quota > 0 ? amount * 100 / quota : 0,
                        quota > 0 ? g.Sum(a => GetDouble(a, "remaining")) * 100 / quota : 0, Expiry(g));
                }
            }
            double total = GetDouble(summary, "totalAccounts"), healthy = GetDouble(summary, "healthyAccounts");
            if (total > 0)
            {
                var detail = healthy + " / " + total + " 正常";
                int cooldown = accounts.Count(a => GetStr(a, "status") == "cooldown");
                int bad = accounts.Count(a => GetStr(a, "status") == "error" || GetStr(a, "status") == "disabled");
                if (cooldown > 0) detail += " · " + cooldown + " 冷却";
                if (bad > 0) detail += " · " + bad + " 异常";
                var keep = accounts.Where(a => a.ContainsKey("keepaliveEnabled") && a["keepaliveEnabled"] is bool);
                if (keep.Any() && keep.All(a => GetBool(a, "keepaliveEnabled"))) detail += " · 保活已开启";
                AddMetric(body, "号池健康", detail, healthy * 100 / total,
                    healthy == total ? _theme.FillGood : healthy > 0 ? _theme.FillWarn : _theme.FillDanger);
            }
            int known = accounts.Count(a => a.ContainsKey("checkinToday") && a["checkinToday"] is bool);
            int done = accounts.Count(a => GetBool(a, "checkinToday"));
            if (known > 0) AddMetric(body, "今日签到", "已签到 " + done + " / " + known,
                done * 100.0 / known, done > 0 ? _theme.FillGood : _theme.FillWarn);

            _countdownText = Label("", 11.5, _theme.TextMuted);
            double active = GetDouble(summary, "spendingAccounts"), window = GetDouble(_state, "spendingWindowMinutes");
            int deducted = accounts.Count(a => GetBool(a, "isSpending") && GetDouble(a, "lastSpentDelta") > 0);
            string activity = active > 0 ? "近 " + (window > 0 ? window : 30) + " 分钟 " +
                (deducted > 0 ? deducted + " 路走分" : active + " 路活跃") : "当前空闲";
            var footer = Line(_countdownText, Label(activity, 11.5, _theme.TextMuted));
            footer.Margin = new Thickness(0, 14, 0, 0);
            footer.Height = 18;
            body.Children.Add(footer);
            return body;
        }

        private UIElement BuildActionRow(string label, Action onClick, bool isBottom = false)
        {
            var border = new Border
            {
                Padding = new Thickness(16, 10, 16, isBottom ? 12 : 10),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                CornerRadius = isBottom ? new CornerRadius(0, 0, 11, 11) : new CornerRadius(0)
            };
            border.MouseEnter += (s, e) => border.Background = _theme.RowHover;
            border.MouseLeave += (s, e) => border.Background = Brushes.Transparent;
            border.MouseLeftButtonUp += (s, e) => onClick();

            var grid = new Grid { Height = 18 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var txt = new TextBlock
            {
                Text = label,
                FontSize = 13,
                Foreground = _theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(txt, 0);
            grid.Children.Add(txt);

            var chev = MakeVectorIcon(isBottom ? "M6,4 L10,8 L6,12" : "M4,6 L8,10 L12,6",
                10, _theme.TextMuted, new Thickness(0));
            Grid.SetColumn(chev, 1);
            grid.Children.Add(chev);

            border.Child = grid;
            return border;
        }

        private UIElement BuildConfigSection(bool hasToken)
        {
            var wrap = new StackPanel { Margin = new Thickness(16, 10, 16, 14) };

            wrap.Children.Add(new TextBlock
            {
                Text = "额度接口地址",
                Height = 18,
                FontSize = 11.5,
                Foreground = _theme.TextMuted,
                Margin = new Thickness(0, 0, 0, 4)
            });

            var currentUrl = GetStr(_state, "endpointUrl");

            _endpointBox = new TextBox
            {
                Text = currentUrl,
                Height = 32,
                FontSize = 12,
                Padding = new Thickness(8, 6, 8, 6),
                Background = _theme.InputBg,
                Foreground = _theme.TextPrimary,
                BorderBrush = _theme.InputBorder,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 10)
            };
            wrap.Children.Add(_endpointBox);

            wrap.Children.Add(new TextBlock
            {
                Text = hasToken ? "只读访问 Token（已加密保存，留空则保持不变）" : "只读访问 Token（将加密保存在系统凭据库）",
                Height = 18,
                FontSize = 11.5,
                Foreground = _theme.TextMuted,
                Margin = new Thickness(0, 0, 0, 4)
            });

            _tokenBox = new PasswordBox
            {
                Height = 32,
                FontSize = 12,
                Padding = new Thickness(8, 6, 8, 6),
                Background = _theme.InputBg,
                Foreground = _theme.TextPrimary,
                BorderBrush = _theme.InputBorder,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 10)
            };
            wrap.Children.Add(_tokenBox);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal };
            var saveBtn = new Border
            {
                Height = 30,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(10, 6, 10, 6),
                CornerRadius = new CornerRadius(7),
                Background = _theme.PrimaryBtnBg,
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = _isBusy ? "保存中..." : "保存并刷新",
                    FontSize = 12,
                    FontWeight = FontWeights.Medium,
                    Foreground = _theme.PrimaryBtnFg
                }
            };
            Action save = async () =>
            {
                if (_isBusy) return;
                var url = _endpointBox.Text != null ? _endpointBox.Text.Trim() : "";
                var tok = _tokenBox.Password != null ? _tokenBox.Password.Trim() : "";
                bool invalidUrl = !url.StartsWith("http://") && !url.StartsWith("https://");
                if (invalidUrl || (!hasToken && string.IsNullOrEmpty(tok)))
                {
                    _inlineNotice = invalidUrl ? "接口地址必须以 http:// 或 https:// 开头" : "请先粘贴只读访问 Token";
                    _inlineNoticeIsError = true;
                    Render();
                    _endpointBox.Text = url;
                    _tokenBox.Password = tok;
                    UpdateLayout();
                    if (_isShown) AnchorAboveStoredPoint();
                    return;
                }
                var payload = new Dictionary<string, object> { { "endpointUrl", url } };
                if (!string.IsNullOrEmpty(tok)) payload["token"] = tok;
                await LoadStateAsync("/save-config", "POST", payload);
                if (!_inlineNoticeIsError)
                {
                    _configExpanded = false;
                    Render();
                    UpdateLayout();
                    if (_isShown) AnchorAboveStoredPoint();
                }
            };
            saveBtn.MouseLeftButtonUp += (s, e) => save();
            wrap.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; save(); }
            };
            btnRow.Children.Add(saveBtn);

            if (hasToken)
            {
                var clearBtn = new Border
                {
                    Height = 32,
                    Margin = new Thickness(8, 0, 0, 0),
                    Padding = new Thickness(10, 6, 10, 6),
                    CornerRadius = new CornerRadius(7),
                    Background = Brushes.Transparent,
                    BorderBrush = _theme.FillDanger,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = "清除 Token",
                        FontSize = 12,
                        Foreground = _theme.FillDanger
                    }
                };
                clearBtn.MouseLeftButtonUp += async (s, e) =>
                {
                    await LoadStateAsync("/clear-token", "POST", null);
                };
                btnRow.Children.Add(clearBtn);
            }

            wrap.Children.Add(btnRow);
            return wrap;
        }

        private UIElement BuildMutedMessage(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                Foreground = _theme.TextMuted,
                Margin = new Thickness(16, 14, 16, 14),
                TextWrapping = TextWrapping.Wrap
            };
        }

        private UIElement BuildAlertBanner(string text, bool isError)
        {
            return new Border
            {
                Margin = new Thickness(12, 4, 12, 8),
                Padding = new Thickness(10, 7, 10, 7),
                CornerRadius = new CornerRadius(7),
                Background = _theme.DetailBg,
                BorderBrush = isError ? _theme.FillDanger : _theme.FillWarn,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 11.5,
                    Foreground = isError ? _theme.FillDanger : _theme.TextSecondary,
                    TextWrapping = TextWrapping.Wrap
                }
            };
        }

        private UIElement BuildDivider()
        {
            return new Border { Height = 1, Background = _theme.Divider };
        }

        private UIElement MakeVectorIcon(string pathData, double size, Brush stroke, Thickness margin)
        {
            var path = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                Stroke = stroke,
                StrokeThickness = 1.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform
            };
            return new Viewbox
            {
                Width = size,
                Height = size,
                Margin = margin,
                VerticalAlignment = VerticalAlignment.Center,
                Child = path
            };
        }

        private Border MakeIconButton(string pathData, string tooltip, Action onClick)
        {
            var btn = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                Child = MakeVectorIcon(pathData, 14, _theme.TextMuted, new Thickness(0))
            };
            btn.MouseEnter += (s, e) => btn.Background = _theme.RowHover;
            btn.MouseLeave += (s, e) => btn.Background = Brushes.Transparent;
            btn.MouseLeftButtonUp += (s, e) => onClick();
            return btn;
        }

        private void UpdateCountdownLabel()
        {
            var snap = GetStr(_state, "status") == "unconfigured" ? null : GetDict(_state, "snapshot");
            var mins = Math.Floor((NowMs() - GetDouble(snap, "fetchedAt")) / 60000);
            if (_updatedText != null)
                _updatedText.Text = snap == null ? "" : _isBusy ? "刷新中..." : mins < 1 ? "刚刚更新"
                    : "更新于 " + (mins < 60 ? mins + " 分钟前" : Math.Floor(mins / 60) + " 小时前");
            if (_countdownText != null) _countdownText.Text = FormatNextRefreshText();
        }

        private string FormatNextRefreshText()
        {
            if (_state == null || !GetBool(_state, "hasToken")) return "";
            double nextMs = GetDouble(_state, "nextRefreshAt");
            if (nextMs <= 0) return "";
            double nowMs = NowMs();
            int remSec = (int)Math.Ceiling((nextMs - nowMs) / 1000.0);
            if (remSec <= 0) return "即将刷新";
            int mins = remSec / 60;
            int secs = remSec % 60;
            if (mins > 0) return string.Format("下次刷新 {0}分 {1:D2}秒后", mins, secs);
            return string.Format("下次刷新 {0}秒后", secs);
        }

        private static string GetStr(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return "";
            return Convert.ToString(dict[key]);
        }

        private static bool GetBool(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return false;
            return dict[key] is bool && (bool)dict[key];
        }

        private static double GetDouble(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return 0;
            try { return Convert.ToDouble(dict[key]); } catch { return 0; }
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key)) return null;
            return dict[key] as Dictionary<string, object>;
        }

        private static List<object> GetList(Dictionary<string, object> dict, string key)
        {
            var res = new List<object>();
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return res;
            var enumerable = dict[key] as IEnumerable;
            if (enumerable != null && !(dict[key] is string))
            {
                foreach (var x in enumerable) res.Add(x);
            }
            return res;
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            string apiBase = null;
            string nonce = "";
            string themeArg = "light";
            bool resident = false;
            bool showImmediately = true;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--api" && i + 1 < args.Length) apiBase = args[++i];
                else if (args[i] == "--nonce" && i + 1 < args.Length) nonce = args[++i];
                else if (args[i] == "--theme" && i + 1 < args.Length) themeArg = args[++i];
                else if (args[i] == "--resident") resident = true;
                else if (args[i] == "--hidden") showImmediately = false;
            }

            if (string.IsNullOrEmpty(apiBase)) return;

            var app = new Application
            {
                ShutdownMode = resident ? ShutdownMode.OnExplicitShutdown : ShutdownMode.OnMainWindowClose
            };
            var win = new PopupWindow(apiBase, nonce, themeArg, resident, showImmediately);
            app.MainWindow = win;
            win.Show();
            app.Run();
        }
    }
}
