using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MemoryOrb
{
    /// <summary>The always-on-top floating memory orb. Renders itself into a per-pixel-alpha layered window.</summary>
    internal sealed class BallForm : Form
    {
        private const int HotkeyId = 0x1901;
        private const int WmHotkey = 0x0312;
        private const uint ModAlt = 0x0001;
        private const uint ModControl = 0x0002;
        private const uint ModShift = 0x0004;
        private const uint ModNoRepeat = 0x4000;

        private enum DockEdge { None, Left, Top, Right, Bottom }

        private readonly AppSettings _settings;
        private readonly bool _autoStart;
        private readonly float _u;
        private readonly int _pixelSize;
        private readonly float _radius;
        private readonly float _cx;
        private readonly float _cy;
        private readonly PointF _cameraCenter;
        private readonly float _cameraRadius;
        private readonly float _dockPeekDepth;
        private readonly float _dockHandleThickness;
        private readonly float _dockHandleLength;
        private readonly float _dockButtonRadius;
        private readonly float _dockThreshold;

        private readonly Font _topFont;
        private readonly Font _bigFont;
        private readonly Font _bottomFont;
        private readonly Font _menuFont;

        private readonly Timer _refreshTimer;
        private readonly Timer _animTimer;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _miHeader;
        private readonly ToolStripMenuItem _miTopProcesses;
        private readonly ToolStripMenuItem _miOptimize;
        private readonly ToolStripMenuItem _miShot;
        private readonly ToolStripMenuItem _miFolder;
        private readonly ToolStripMenuItem _miAutoStart;
        private readonly ToolStripMenuItem _miTopMost;
        private readonly ToolStripMenuItem _miAutoDock;
        private readonly ToolStripMenuItem _miUndock;
        private readonly ToolStripMenuItem _miElevate;
        private readonly ToolStripMenuItem _miAbout;
        private readonly ToolStripMenuItem _miExit;

        private MemoryInfo _memory;
        private bool _elevated;
        private bool _cleaning;
        private bool _busyCapturing;

        private float _hover;
        private float _hoverTarget;
        private bool _cameraHover;
        private float _animPhase;
        private DateTime _lastAnimUtc;
        private DateTime _rippleStartUtc = DateTime.MinValue;
        private Color _rippleColor;

        private bool _pressed;
        private bool _dragMoved;
        private bool _pressedOnCamera;
        private Point _downScreen;
        private Point _downLocation;
        private bool _suppressDockOnThisDrag;

        // Edge docking.
        private DockEdge _dockEdge = DockEdge.None;
        private Rectangle _dockArea;
        private int _dockAnchor;
        private string _dockScreenName = "";
        private bool _dockReveal;
        private float _dockSlide;
        private bool _dockHoverIcon;
        private DateTime _dockLeaveUtc = DateTime.MinValue;
        private int _normalLeft = int.MinValue;
        private int _normalTop = int.MinValue;

        private bool _hotkeyRegistered;
        private string _hotkeyText = "";

        // Layered-window surface.
        private Bitmap _surfaceBitmap;
        private IntPtr _memDc = IntPtr.Zero;
        private IntPtr _dibSection = IntPtr.Zero;
        private IntPtr _dibBits = IntPtr.Zero;
        private IntPtr _oldBitmap = IntPtr.Zero;
        private byte[] _rowBuffer;

        public BallForm(AppSettings settings, bool autoStart)
        {
            _settings = settings;
            _autoStart = autoStart;
            _u = UiUtil.DpiScale;
            _pixelSize = (int)Math.Round(172f * _u);
            _radius = 72f * _u;
            _cx = _pixelSize / 2f;
            _cy = _pixelSize / 2f;
            _cameraCenter = new PointF(_cx + _radius * 0.62f, _cy - _radius * 0.62f);
            _cameraRadius = 16.5f * _u;
            _dockPeekDepth = 60f * _u;
            _dockHandleThickness = Math.Max(4f, 6f * _u);
            _dockHandleLength = 46f * _u;
            _dockButtonRadius = 20f * _u;
            _dockThreshold = 34f * _u;
            _rippleColor = Color.FromArgb(53, 224, 193);

            _memory = MemoryCleaner.GetMemoryInfoSafe();
            _elevated = MemoryCleaner.IsAdministrator();

            _topFont = UiUtil.Font(11f * _u, FontStyle.Regular);
            _bigFont = UiUtil.Font(27f * _u, FontStyle.Bold);
            _bottomFont = UiUtil.Font(9.5f * _u, FontStyle.Regular);
            _menuFont = UiUtil.Font(13f * _u, FontStyle.Regular);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            TopMost = _settings.AlwaysOnTop;
            Text = "MemoryOrb";
            Size = new Size(_pixelSize, _pixelSize);
            BackColor = Color.FromArgb(15, 18, 24);
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            _lastAnimUtc = DateTime.UtcNow;

            _refreshTimer = new Timer();
            _refreshTimer.Interval = 1000;
            _refreshTimer.Tick += OnRefreshTick;

            _animTimer = new Timer();
            _animTimer.Interval = 33;
            _animTimer.Tick += OnAnimationTick;

            // Context menu.
            _menu = new ContextMenuStrip();
            _menu.Font = _menuFont;
            _menu.Renderer = new DarkMenuRenderer();
            _menu.ShowCheckMargin = true;
            _menu.ShowImageMargin = false;
            _menu.BackColor = Color.FromArgb(23, 29, 42);
            _menu.ForeColor = Color.FromArgb(218, 227, 242);
            _menu.Padding = new Padding(0, 4, 0, 4);

            _miHeader = new ToolStripMenuItem();
            _miHeader.Enabled = false;
            _miTopProcesses = new ToolStripMenuItem();
            _miTopProcesses.Enabled = false;
            _miTopProcesses.Visible = false;
            _miOptimize = new ToolStripMenuItem("一键加速");
            _miShot = new ToolStripMenuItem("区域截图");
            _miFolder = new ToolStripMenuItem("更换截图保存位置…");
            _miAutoStart = new ToolStripMenuItem("开机自启动");
            _miTopMost = new ToolStripMenuItem("始终置顶");
            _miAutoDock = new ToolStripMenuItem("贴边自动隐藏");
            _miUndock = new ToolStripMenuItem("取消贴边，显示完整加速球");
            _miElevate = new ToolStripMenuItem("以管理员身份重启");
            _miAbout = new ToolStripMenuItem("关于 MemoryOrb");
            _miExit = new ToolStripMenuItem("退出");

            _miOptimize.Click += delegate { StartOptimize(); };
            _miShot.Click += delegate { StartCapture(); };
            _miFolder.Click += delegate { ChooseSaveFolder(); };
            _miAutoStart.Click += delegate { ToggleAutoStart(); };
            _miTopMost.Click += delegate { ToggleTopMost(); };
            _miAutoDock.Click += delegate { ToggleAutoDock(); };
            _miUndock.Click += delegate
            {
                UndockToNormal();
                ShowToast("已取消贴边", "加速球已恢复显示");
            };
            _miElevate.Click += delegate { RestartElevated(); };
            _miAbout.Click += delegate { ShowAbout(); };
            _miExit.Click += delegate { Close(); };

            _menu.Items.Add(_miHeader);
            _menu.Items.Add(_miTopProcesses);
            _menu.Items.Add(_miOptimize);
            _menu.Items.Add(_miShot);
            _menu.Items.Add(_miFolder);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_miAutoStart);
            _menu.Items.Add(_miTopMost);
            _menu.Items.Add(_miAutoDock);
            _menu.Items.Add(_miUndock);
            _menu.Items.Add(_miElevate);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_miAbout);
            _menu.Items.Add(_miExit);
            _menu.Opening += OnMenuOpening;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00080000; // WS_EX_LAYERED
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                return cp;
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        // ------------------------------------------------------------------ lifecycle

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            SetupInitialPosition();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            CreateSurface();
            RegisterHotkey();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _refreshTimer.Start();
            _memory = MemoryCleaner.GetMemoryInfoSafe();
            RenderToScreen();
            // 恢复上次的贴边状态时不会经过 DockToEdge，这里必须启动动画/轮询计时器，
            // 否则重启后隐藏把手永远不会检测鼠标悬停，也无法再次滑出。
            if (_dockEdge != DockEdge.None) StartAnimationIfNeeded();

            // 自启动项指向的 exe 如果已被移动/清理（例如桌面旧副本被删），自动把它改指向当前程序。
            // 放到后台线程执行：某些安全软件会逐个扫描 Run 项写入，同步写可能让界面卡住数秒。
            AutoStart.LogMessage("界面已显示, 开始自启动自检");
            string exePath = Application.ExecutablePath;
            AutoStart.LogMessage("自检已转入后台线程, 界面线程继续运行");
            Task.Run(delegate
            {
                bool repaired = false;
                try
                {
                    string previousTarget;
                    repaired = AutoStart.RepairIfBroken(exePath, out previousTarget);
                }
                catch (Exception ex)
                {
                    AutoStart.LogMessage("自启动自检异常: " + ex.GetType().Name + ": " + ex.Message);
                }

                if (repaired)
                {
                    RunOnUi(delegate { ShowToast("开机自启动已修复", "原启动路径已失效，已指向当前程序"); });
                }
                else
                {
                    RunOnUi(delegate
                    {
                        if (_settings.HintShown || _autoStart) return;
                        _settings.HintShown = true;
                        _settings.Save();
                        string detail = "左键点击圆球加速 · 右上角相机截图";
                        if (!string.IsNullOrEmpty(_hotkeyText)) detail += " · " + _hotkeyText;
                        ShowToast("MemoryOrb 已就绪", detail);
                    });
                }
            });
        }

        /// <summary>从后台线程安全地回到界面线程执行；窗口已销毁时静默忽略。</summary>
        private void RunOnUi(Action action)
        {
            try
            {
                if (IsDisposed) return;
                if (IsHandleCreated && InvokeRequired) BeginInvoke(action);
                else action();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && IsHandleCreated) RenderToScreen();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SavePosition();
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _refreshTimer.Stop();
            _animTimer.Stop();
            _refreshTimer.Dispose();
            _animTimer.Dispose();
            if (_hotkeyRegistered)
            {
                Native.UnregisterHotKey(Handle, HotkeyId);
                _hotkeyRegistered = false;
            }
            _menu.Dispose();
            _topFont.Dispose();
            _bigFont.Dispose();
            _bottomFont.Dispose();
            _menuFont.Dispose();
            CleanupSurface();
            base.OnFormClosed(e);
        }

        private void CleanupSurface()
        {
            if (_memDc != IntPtr.Zero && _oldBitmap != IntPtr.Zero)
            {
                Native.SelectObject(_memDc, _oldBitmap);
                _oldBitmap = IntPtr.Zero;
            }
            if (_dibSection != IntPtr.Zero)
            {
                Native.DeleteObject(_dibSection);
                _dibSection = IntPtr.Zero;
                _dibBits = IntPtr.Zero;
            }
            if (_memDc != IntPtr.Zero)
            {
                Native.DeleteDC(_memDc);
                _memDc = IntPtr.Zero;
            }
            if (_surfaceBitmap != null)
            {
                _surfaceBitmap.Dispose();
                _surfaceBitmap = null;
            }
        }

        private void CreateSurface()
        {
            CleanupSurface();
            _surfaceBitmap = new Bitmap(_pixelSize, _pixelSize, PixelFormat.Format32bppPArgb);
            _rowBuffer = new byte[_pixelSize * 4];

            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            try
            {
                _memDc = Native.CreateCompatibleDC(screenDc);
                if (_memDc == IntPtr.Zero) return;

                Native.BITMAPINFOHEADER header = new Native.BITMAPINFOHEADER();
                header.biSize = (uint)Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER));
                header.biWidth = _pixelSize;
                header.biHeight = -_pixelSize; // top-down DIB
                header.biPlanes = 1;
                header.biBitCount = 32;
                header.biCompression = 0; // BI_RGB
                header.biSizeImage = (uint)(_pixelSize * _pixelSize * 4);

                _dibSection = Native.CreateDIBSection(_memDc, ref header, 0, out _dibBits, IntPtr.Zero, 0);
                if (_dibSection == IntPtr.Zero)
                {
                    _dibBits = IntPtr.Zero;
                    return;
                }
                _oldBitmap = Native.SelectObject(_memDc, _dibSection);
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        // ------------------------------------------------------------------ positioning

        private void SetupInitialPosition()
        {
            Rectangle target;
            if (_settings.HasPosition)
            {
                Rectangle saved = new Rectangle(_settings.X, _settings.Y, _pixelSize, _pixelSize);
                Screen screen = Screen.FromRectangle(saved);
                target = ClampToWorkingArea(saved, screen.WorkingArea);
            }
            else
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                target = new Rectangle(
                    wa.Right - _pixelSize - (int)Math.Round(12f * _u),
                    wa.Bottom - _pixelSize - (int)Math.Round(48f * _u),
                    _pixelSize, _pixelSize);
                target = ClampToWorkingArea(target, wa);
            }
            Bounds = target;
            _normalLeft = target.X;
            _normalTop = target.Y;
            RestoreDockState();
        }

        private void RestoreDockState()
        {
            if (!_settings.AutoDock) return;
            if (string.IsNullOrEmpty(_settings.DockEdge) || _settings.DockAnchor == int.MinValue) return;
            DockEdge edge;
            if (!Enum.TryParse<DockEdge>(_settings.DockEdge, true, out edge) || edge == DockEdge.None) return;
            Screen screen = FindDockScreen(_settings.DockScreen, edge, _settings.DockAnchor);
            if (screen == null) return;
            _dockEdge = edge;
            _dockArea = screen.WorkingArea;
            _dockScreenName = screen.DeviceName ?? "";
            _dockAnchor = ClampDockAnchor(_settings.DockAnchor, edge, _dockArea);
            _dockReveal = false;
            _dockSlide = 0f;
            _dockHoverIcon = false;
            _dockLeaveUtc = DateTime.MinValue;
            UpdateDockBounds();
        }

        private static Rectangle ClampToWorkingArea(Rectangle r, Rectangle wa)
        {
            int width = Math.Min(r.Width, wa.Width);
            int height = Math.Min(r.Height, wa.Height);
            int x = Math.Max(wa.Left, Math.Min(r.X, wa.Right - width));
            int y = Math.Max(wa.Top, Math.Min(r.Y, wa.Bottom - height));
            return new Rectangle(x, y, width, height);
        }

        private void SavePosition()
        {
            if (_dockEdge != DockEdge.None)
            {
                _settings.X = _normalLeft;
                _settings.Y = _normalTop;
                _settings.DockEdge = _dockEdge.ToString();
                _settings.DockAnchor = _dockAnchor;
                _settings.DockScreen = _dockScreenName ?? "";
            }
            else
            {
                if (Bounds.Width < 1) return;
                _normalLeft = Left;
                _normalTop = Top;
                _settings.X = Left;
                _settings.Y = Top;
                _settings.DockEdge = "";
                _settings.DockAnchor = int.MinValue;
                _settings.DockScreen = "";
            }
            _settings.Save();
        }
        // ------------------------------------------------------------------ edge docking

        private int ClampDockAnchor(int anchor, DockEdge edge, Rectangle wa)
        {
            float margin = Math.Max(_dockButtonRadius, _dockHandleLength * 0.5f) + 8f * _u;
            if (edge == DockEdge.Left || edge == DockEdge.Right)
            {
                int min = wa.Top + (int)Math.Round(margin);
                int max = wa.Bottom - (int)Math.Round(margin);
                if (max < min) return wa.Top + wa.Height / 2;
                if (anchor < min) return min;
                if (anchor > max) return max;
                return anchor;
            }
            int xmin = wa.Left + (int)Math.Round(margin);
            int xmax = wa.Right - (int)Math.Round(margin);
            if (xmax < xmin) return wa.Left + wa.Width / 2;
            if (anchor < xmin) return xmin;
            if (anchor > xmax) return xmax;
            return anchor;
        }

        private static Screen FindDockScreen(string deviceName, DockEdge edge, int anchor)
        {
            Screen fallback = null;
            foreach (Screen s in Screen.AllScreens)
            {
                Rectangle wa = s.WorkingArea;
                bool contains = (edge == DockEdge.Left || edge == DockEdge.Right)
                    ? anchor >= wa.Top && anchor <= wa.Bottom
                    : anchor >= wa.Left && anchor <= wa.Right;
                if (!contains) continue;
                if (!string.IsNullOrEmpty(deviceName) && string.Equals(s.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                    return s;
                if (fallback == null) fallback = s;
            }
            if (fallback != null) return fallback;
            return Screen.PrimaryScreen;
        }

        private void UpdateDockBounds()
        {
            if (_dockEdge == DockEdge.None) return;
            float extentF = _dockHandleThickness + (_dockPeekDepth - _dockHandleThickness) * _dockSlide;
            int extent = (int)Math.Round(extentF);
            int anchorOffsetX = (int)Math.Round(_cx);
            int anchorOffsetY = (int)Math.Round(_cy);
            int left;
            int top;
            switch (_dockEdge)
            {
                case DockEdge.Right:
                    left = _dockArea.Right - extent;
                    top = _dockAnchor - anchorOffsetY;
                    break;
                case DockEdge.Left:
                    left = _dockArea.Left - (_pixelSize - extent);
                    top = _dockAnchor - anchorOffsetY;
                    break;
                case DockEdge.Top:
                    left = _dockAnchor - anchorOffsetX;
                    top = _dockArea.Top - (_pixelSize - extent);
                    break;
                case DockEdge.Bottom:
                    left = _dockAnchor - anchorOffsetX;
                    top = _dockArea.Bottom - extent;
                    break;
                default:
                    return;
            }
            Location = new Point(left, top);
        }

        private void DockToEdge(DockEdge edge, Screen screen, Rectangle normalBounds)
        {
            if (edge == DockEdge.None || screen == null) return;
            _normalLeft = normalBounds.X;
            _normalTop = normalBounds.Y;
            _dockEdge = edge;
            _dockArea = screen.WorkingArea;
            _dockScreenName = screen.DeviceName ?? "";
            int centerAlong = (edge == DockEdge.Left || edge == DockEdge.Right)
                ? normalBounds.Top + (int)Math.Round(_cy)
                : normalBounds.Left + (int)Math.Round(_cx);
            _dockAnchor = ClampDockAnchor(centerAlong, edge, _dockArea);
            _dockReveal = false;
            _dockSlide = 0f;
            _dockHoverIcon = false;
            _dockLeaveUtc = DateTime.MinValue;
            _hover = 0f;
            _hoverTarget = 0f;
            _cameraHover = false;
            _pressed = false;
            _dragMoved = false;
            _pressedOnCamera = false;
            _suppressDockOnThisDrag = false;
            Cursor = Cursors.Default;
            UpdateDockBounds();
            SavePosition();
            StartAnimationIfNeeded();
            RenderToScreen();
        }

        private void UndockToNormal()
        {
            if (_dockEdge == DockEdge.None) return;
            _dockEdge = DockEdge.None;
            _dockReveal = false;
            _dockSlide = 0f;
            _dockHoverIcon = false;
            _dockLeaveUtc = DateTime.MinValue;
            _pressed = false;
            _dragMoved = false;
            _pressedOnCamera = false;
            _suppressDockOnThisDrag = false;
            _hover = 0f;
            _hoverTarget = 0f;
            _cameraHover = false;
            Cursor = Cursors.Default;

            int nx = _normalLeft;
            int ny = _normalTop;
            if (nx == int.MinValue || ny == int.MinValue)
            {
                Rectangle wa = _dockArea.Width > 0 ? _dockArea : Screen.PrimaryScreen.WorkingArea;
                nx = wa.Right - _pixelSize - (int)Math.Round(12f * _u);
                ny = wa.Bottom - _pixelSize - (int)Math.Round(48f * _u);
            }
            Rectangle target = new Rectangle(nx, ny, _pixelSize, _pixelSize);
            Screen screen = Screen.FromRectangle(target);
            Bounds = ClampToWorkingArea(target, screen.WorkingArea);
            _normalLeft = Left;
            _normalTop = Top;
            SavePosition();
            RenderToScreen();
        }

        private void PullOutFromDock(Point cursor)
        {
            if (_dockEdge == DockEdge.None) return;
            _dockEdge = DockEdge.None;
            _dockReveal = false;
            _dockSlide = 0f;
            _dockHoverIcon = false;
            _dockLeaveUtc = DateTime.MinValue;
            _cameraHover = false;
            _hover = 0f;
            _hoverTarget = 0f;
            _pressedOnCamera = false;
            _suppressDockOnThisDrag = true;
            int x = cursor.X - (int)Math.Round(_cx);
            int y = cursor.Y - (int)Math.Round(_cy);
            _downScreen = cursor;
            _downLocation = new Point(x, y);
            _normalLeft = x;
            _normalTop = y;
            Location = new Point(x, y);
            Cursor = Cursors.SizeAll;
            RenderToScreen();
        }

        private void SetDockRevealed(bool reveal)
        {
            if (_dockEdge == DockEdge.None) return;
            if (_dockReveal == reveal) return;
            _dockReveal = reveal;
            _dockLeaveUtc = DateTime.MinValue;
            if (!reveal)
            {
                _dockHoverIcon = false;
                Cursor = Cursors.Default;
            }
            StartAnimationIfNeeded();
        }

        private void ToggleAutoDock()
        {
            _settings.AutoDock = !_settings.AutoDock;
            _settings.Save();
            if (!_settings.AutoDock && _dockEdge != DockEdge.None)
            {
                UndockToNormal();
                ShowToast("贴边自动隐藏已关闭", "已恢复显示完整加速球");
                return;
            }
            if (_settings.AutoDock)
                ShowToast("贴边自动隐藏已开启", "把加速球拖到屏幕边缘，松手后会自动收起");
            else
                ShowToast("贴边自动隐藏已关闭", "加速球不会再自动贴边");
        }

        private PointF DockIconCanvasCenter()
        {
            switch (_dockEdge)
            {
                case DockEdge.Right:
                    return new PointF(_dockPeekDepth * 0.5f, _cy);
                case DockEdge.Left:
                    return new PointF(_pixelSize - _dockPeekDepth * 0.5f, _cy);
                case DockEdge.Top:
                    return new PointF(_cx, _pixelSize - _dockPeekDepth * 0.5f);
                case DockEdge.Bottom:
                    return new PointF(_cx, _dockPeekDepth * 0.5f);
                default:
                    return new PointF(_cx, _cy);
            }
        }

        private bool IsInDockIconCanvas(PointF p)
        {
            if (_dockEdge == DockEdge.None) return false;
            PointF c = DockIconCanvasCenter();
            float dx = p.X - c.X;
            float dy = p.Y - c.Y;
            float r = _dockButtonRadius * 1.08f + 2f * _u;
            return dx * dx + dy * dy <= r * r;
        }

        private bool IsInDockHandleCanvas(PointF p)
        {
            if (_dockEdge == DockEdge.None) return false;
            float ht = _dockHandleThickness + 4f * _u;
            float hl = _dockHandleLength + 6f * _u;
            RectangleF r;
            switch (_dockEdge)
            {
                case DockEdge.Right:
                    r = new RectangleF(0f, _cy - hl * 0.5f, ht, hl);
                    break;
                case DockEdge.Left:
                    r = new RectangleF(_pixelSize - ht, _cy - hl * 0.5f, ht, hl);
                    break;
                case DockEdge.Top:
                    r = new RectangleF(_cx - hl * 0.5f, _pixelSize - ht, hl, ht);
                    break;
                case DockEdge.Bottom:
                    r = new RectangleF(_cx - hl * 0.5f, 0f, hl, ht);
                    break;
                default:
                    return false;
            }
            return r.Contains(p);
        }

        private bool IsInDockIconScreen(Point c)
        {
            if (_dockEdge == DockEdge.None) return false;
            PointF ic = DockIconCanvasCenter();
            float sx = Left + ic.X;
            float sy = Top + ic.Y;
            float dx = c.X - sx;
            float dy = c.Y - sy;
            float r = _dockButtonRadius * 1.08f + 2f * _u;
            return dx * dx + dy * dy <= r * r;
        }

        private void GetDockDepthAndAlong(Point c, out float depth, out float along)
        {
            switch (_dockEdge)
            {
                case DockEdge.Left:
                    depth = c.X - _dockArea.Left;
                    along = c.Y - _dockAnchor;
                    break;
                case DockEdge.Right:
                    depth = _dockArea.Right - c.X;
                    along = c.Y - _dockAnchor;
                    break;
                case DockEdge.Top:
                    depth = c.Y - _dockArea.Top;
                    along = c.X - _dockAnchor;
                    break;
                case DockEdge.Bottom:
                    depth = _dockArea.Bottom - c.Y;
                    along = c.X - _dockAnchor;
                    break;
                default:
                    depth = -1f;
                    along = 0f;
                    break;
            }
        }

        private bool IsInDockHotZone(Point c)
        {
            if (_dockEdge == DockEdge.None) return false;
            float depth;
            float along;
            GetDockDepthAndAlong(c, out depth, out along);
            float hotDepth = Math.Max(_dockHandleThickness + 3f * _u, 8f * _u);
            float halfLen = _dockHandleLength * 0.5f + 6f * _u;
            return depth >= 0f && depth <= hotDepth && Math.Abs(along) <= halfLen;
        }

        private bool IsInDockRevealZone(Point c)
        {
            if (_dockEdge == DockEdge.None) return false;
            float depth;
            float along;
            GetDockDepthAndAlong(c, out depth, out along);
            return depth >= 0f && depth <= _dockPeekDepth + 2f * _u &&
                   Math.Abs(along) <= _dockButtonRadius + 10f * _u;
        }

        /// <summary>Polls the real mouse position while docked. Returns true when the visual state changed.</summary>
        private bool UpdateDockPointerState()
        {
            if (_dockEdge == DockEdge.None) return false;
            bool changed = false;
            Point c = Cursor.Position;
            if (_menu.Visible || _pressed)
            {
                _dockLeaveUtc = DateTime.MinValue;
            }
            else if (!_dockReveal)
            {
                if (IsInDockHotZone(c))
                {
                    _dockReveal = true;
                    _dockLeaveUtc = DateTime.MinValue;
                    changed = true;
                }
            }
            else
            {
                if (IsInDockRevealZone(c))
                {
                    _dockLeaveUtc = DateTime.MinValue;
                }
                else if (_dockLeaveUtc == DateTime.MinValue)
                {
                    _dockLeaveUtc = DateTime.UtcNow;
                }
                else if ((DateTime.UtcNow - _dockLeaveUtc).TotalMilliseconds >= 650.0)
                {
                    _dockReveal = false;
                    _dockHoverIcon = false;
                    _dockLeaveUtc = DateTime.MinValue;
                    Cursor = Cursors.Default;
                    changed = true;
                }
            }

            bool hoverNow = _dockReveal && _dockSlide > 0.75f && IsInDockIconScreen(c);
            if (hoverNow != _dockHoverIcon)
            {
                _dockHoverIcon = hoverNow;
                Cursor = hoverNow ? Cursors.Hand : Cursors.Default;
                changed = true;
            }
            return changed;
        }

        private bool TryDockFromBounds(Rectangle bounds, Screen screen)
        {
            if (!_settings.AutoDock || screen == null) return false;
            Rectangle wa = screen.WorkingArea;
            float leftGap = (bounds.Left + _cx - _radius) - wa.Left;
            float rightGap = wa.Right - (bounds.Left + _cx + _radius);
            float topGap = (bounds.Top + _cy - _radius) - wa.Top;
            float bottomGap = wa.Bottom - (bounds.Top + _cy + _radius);

            float best = _dockThreshold;
            DockEdge edge = DockEdge.None;
            if (leftGap <= best) { best = leftGap; edge = DockEdge.Left; }
            if (rightGap < best) { best = rightGap; edge = DockEdge.Right; }
            if (topGap < best) { best = topGap; edge = DockEdge.Top; }
            if (bottomGap < best) { best = bottomGap; edge = DockEdge.Bottom; }
            if (edge == DockEdge.None) return false;
            DockToEdge(edge, screen, bounds);
            return true;
        }

        // ------------------------------------------------------------------ hotkey

        private void RegisterHotkey()
        {
            _hotkeyRegistered = Native.RegisterHotKey(Handle, HotkeyId, ModControl | ModAlt | ModNoRepeat, (uint)Keys.A);
            if (_hotkeyRegistered)
            {
                _hotkeyText = "Ctrl+Alt+A";
                return;
            }
            _hotkeyRegistered = Native.RegisterHotKey(Handle, HotkeyId, ModControl | ModShift | ModNoRepeat, (uint)Keys.A);
            if (_hotkeyRegistered)
            {
                _hotkeyText = "Ctrl+Shift+A";
                return;
            }
            _hotkeyText = "";
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmHotkey && m.WParam.ToInt32() == HotkeyId)
            {
                if (!_busyCapturing && Visible) StartCapture();
                return;
            }
            base.WndProc(ref m);
        }

        // ------------------------------------------------------------------ menu

        private void OnMenuOpening(object sender, CancelEventArgs e)
        {
            UpdateMenuState();
        }

        private void UpdateMenuState()
        {
            if (_memory.TotalBytes > 0)
            {
                ulong used = _memory.TotalBytes > _memory.AvailableBytes ? _memory.TotalBytes - _memory.AvailableBytes : 0;
                _miHeader.Text = "内存 " + UiUtil.FormatGb(used) + " / " + UiUtil.FormatGb(_memory.TotalBytes) + " GB · " + _memory.LoadPercent + "%";
            }
            else
            {
                _miHeader.Text = "内存信息读取中…";
            }
            _miShot.ShortcutKeyDisplayString = _hotkeyText;
            AutoStartState autoState = AutoStart.GetState();
            _miAutoStart.Checked = autoState == AutoStartState.Enabled;
            _miAutoStart.Text = autoState == AutoStartState.Broken ? "开机自启动（启动项失效 · 点击修复）" : "开机自启动";
            string topProcesses = MemoryCleaner.GetTopProcessSummary(2);
            _miTopProcesses.Text = "内存大户：" + topProcesses;
            _miTopProcesses.Visible = topProcesses.Length > 0;
            _miTopMost.Checked = TopMost;
            _miAutoDock.Checked = _settings.AutoDock;
            _miUndock.Visible = _dockEdge != DockEdge.None;
            _miElevate.Visible = !_elevated;
            _miOptimize.Enabled = !_cleaning;
        }

        private void ToggleAutoStart()
        {
            AutoStartState state = AutoStart.GetState();
            bool enable = state != AutoStartState.Enabled;
            string exePath = Application.ExecutablePath;
            _miAutoStart.Enabled = false;
            Task.Run(delegate
            {
                string title;
                string detail;
                try
                {
                    AutoStart.SetEnabled(enable, exePath);
                    AutoStart.LogMessage(enable ? "菜单开启自启动成功: " + exePath : "菜单关闭自启动成功");
                    if (enable)
                    {
                        title = "开机自启动已开启";
                        detail = state == AutoStartState.Broken ? "已修复失效的启动项" : "登录 Windows 后自动启动";
                    }
                    else
                    {
                        title = "开机自启动已关闭";
                        detail = "下次登录 Windows 不再自动启动";
                    }
                }
                catch (Exception ex)
                {
                    AutoStart.LogMessage("菜单设置自启动失败: " + ex.GetType().Name + ": " + ex.Message);
                    title = "设置失败";
                    detail = ex.Message;
                }
                RunOnUi(delegate
                {
                    _miAutoStart.Enabled = true;
                    ShowToast(title, detail);
                });
            });
        }

        private void ToggleTopMost()
        {
            _settings.AlwaysOnTop = !_settings.AlwaysOnTop;
            TopMost = _settings.AlwaysOnTop;
            _settings.Save();
        }

        private void ChooseSaveFolder()
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择截图保存位置";
                dialog.ShowNewFolderButton = true;
                string current = _settings.GetSaveDir();
                if (Directory.Exists(current)) dialog.SelectedPath = current;

                bool previousTopMost = TopMost;
                TopMost = false;
                try
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(dialog.SelectedPath))
                    {
                        _settings.SaveDir = dialog.SelectedPath;
                        _settings.Save();
                        ShowToast("截图保存位置已更新", dialog.SelectedPath);
                    }
                }
                catch (Exception ex)
                {
                    ShowToast("保存位置未更新", ex.Message);
                }
                finally
                {
                    TopMost = previousTopMost;
                }
            }
        }

        private void ShowAbout()
        {
            bool previousTopMost = TopMost;
            TopMost = false;
            try
            {
                string text =
                    "MemoryOrb 1.3\n\n" +
                    "• 左键点击圆球：整理内存工作集\n" +
                    "• 拖动圆球：移动位置\n" +
                    "• 拖到屏幕边缘松手：自动贴边隐藏，鼠标移到边缘可唤出截图按钮\n" +
                    "• 点击右上角相机：区域截图并标注，自动复制到剪贴板\n" +
                    "• 右键点击圆球：打开功能菜单\n" +
                    (_hotkeyText.Length > 0 ? "• 全局截图快捷键：" + _hotkeyText + "\n" : "") +
                    "\n权限：" + (_elevated ? "管理员（深度加速可用）" : "标准用户（以管理员身份重启可深度加速）") +
                    "\n开机自启动：" + DescribeAutoStart() +
                    "\n\n内存加速会回收后台进程的工作集" + (_elevated ? "并清理系统备用内存列表" : "") + "，被回收的数据由系统在需要时重新载入。" +
                    "\n\n设计参考的开源项目：sanqiuyef/accel-ball、goShot。";
                MessageBox.Show(this, text, "关于 MemoryOrb", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            finally
            {
                TopMost = previousTopMost;
            }
        }

        private static string DescribeAutoStart()
        {
            AutoStartState state = AutoStart.GetState();
            if (state == AutoStartState.Enabled)
            {
                string target = AutoStart.GetRegisteredTarget();
                return "已开启（" + target + "）";
            }
            if (state == AutoStartState.Broken) return "启动项失效（右键菜单点击“开机自启动”即可修复）";
            return "未开启";
        }

        private void RestartElevated()
        {
            if (_elevated) return;
            try
            {
                ProcessStartInfo info = new ProcessStartInfo();
                info.FileName = Application.ExecutablePath;
                info.Arguments = "--elevated";
                info.Verb = "runas";
                info.UseShellExecute = true;
                Process.Start(info);
                BeginInvoke(new Action(Close));
            }
            catch (Win32Exception)
            {
                ShowToast("未切换权限", "已取消管理员授权");
            }
            catch (Exception ex)
            {
                ShowToast("切换权限失败", ex.Message);
            }
        }

        private void ShowToast(string title, string detail)
        {
            if (!Visible || IsDisposed) return;
            Screen screen = Screen.FromControl(this);
            ToastForm.ShowToast(title, detail, Bounds, screen.WorkingArea, _u);
        }

        // ------------------------------------------------------------------ memory refresh / optimize

        private void OnRefreshTick(object sender, EventArgs e)
        {
            MemoryInfo info = MemoryCleaner.GetMemoryInfoSafe();
            bool changed = info.TotalBytes != _memory.TotalBytes;
            if (!changed && info.TotalBytes > 0 && _memory.TotalBytes > 0)
            {
                // 只在“显示出来”的数值变化时才重绘：百分比或保留一位小数的已用内存。
                // 避免后台内存小幅波动也每秒重画整个 GDI+ 球体。
                ulong usedNew = info.TotalBytes > info.AvailableBytes ? info.TotalBytes - info.AvailableBytes : 0;
                ulong usedOld = _memory.TotalBytes > _memory.AvailableBytes ? _memory.TotalBytes - _memory.AvailableBytes : 0;
                changed = info.LoadPercent != _memory.LoadPercent ||
                          UiUtil.FormatGb(usedNew) != UiUtil.FormatGb(usedOld);
            }
            _memory = info;
            if (changed && Visible) RenderToScreen();
        }

        private async void StartOptimize()
        {
            if (_cleaning) return;
            _cleaning = true;
            _rippleStartUtc = DateTime.MinValue;
            StartAnimationIfNeeded();
            if (Visible) RenderToScreen();

            CleanResult result = null;
            string error = null;
            try
            {
                result = await Task.Run(delegate { return MemoryCleaner.Clean(); });
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            if (IsDisposed || Disposing) return;

            _cleaning = false;
            if (result != null)
            {
                _memory = result.After;
                _rippleColor = AccentColor(_memory.LoadPercent);
                _rippleStartUtc = DateTime.UtcNow;
                RenderToScreen();

                if (result.DeepCleaned)
                {
                    string detail = result.CleanedProcesses + " 个进程";
                    if (result.AvailableGain > 0) detail += " · 可用内存 +" + UiUtil.FormatBytes(result.AvailableGain);
                    else detail += " · 已清理备用内存列表";
                    ShowToast("深度加速完成", detail);
                }
                else if (result.TrimmedBytes >= 1024 * 1024)
                {
                    ShowToast("加速完成", "整理了 " + result.CleanedProcesses + " 个进程 · 工作集 -" + UiUtil.FormatBytes(result.TrimmedBytes));
                }
                else
                {
                    ShowToast("加速完成", "已整理 " + result.CleanedProcesses + " 个进程的工作集");
                }
            }
            else
            {
                _memory = MemoryCleaner.GetMemoryInfoSafe();
                RenderToScreen();
                ShowToast("加速未完成", error ?? "未知错误");
            }

            if (!Visible) return;
            if (!_animTimer.Enabled)
            {
                _lastAnimUtc = DateTime.UtcNow;
                _animTimer.Start();
            }
        }

        private void StartAnimationIfNeeded()
        {
            if (_animTimer.Enabled) return;
            _lastAnimUtc = DateTime.UtcNow;
            _animTimer.Start();
        }

        private void OnAnimationTick(object sender, EventArgs e)
        {
            float dt = (float)(DateTime.UtcNow - _lastAnimUtc).TotalSeconds;
            _lastAnimUtc = DateTime.UtcNow;
            if (dt < 0f) dt = 0f;
            if (dt > 0.1f) dt = 0.1f;

            _animPhase += dt * (_cleaning ? 4.3f : 2.1f);

            float diff = _hoverTarget - _hover;
            _hover += diff * Math.Min(1f, dt * 14f);
            bool hoverActive = Math.Abs(_hoverTarget - _hover) > 0.01f;
            if (!hoverActive) _hover = _hoverTarget;

            bool rippleActive = false;
            if (_rippleStartUtc != DateTime.MinValue)
            {
                double elapsed = (DateTime.UtcNow - _rippleStartUtc).TotalSeconds;
                if (elapsed >= 0 && elapsed < 0.9) rippleActive = true;
                else _rippleStartUtc = DateTime.MinValue;
            }

            bool dockAnimating = false;
            bool dockStateChanged = false;
            if (_dockEdge != DockEdge.None)
            {
                float dockTarget = _dockReveal ? 1f : 0f;
                float dockDiff = dockTarget - _dockSlide;
                if (Math.Abs(dockDiff) > 0.001f)
                {
                    _dockSlide += dockDiff * Math.Min(1f, dt * 16f);
                    if (Math.Abs(dockTarget - _dockSlide) <= 0.01f) _dockSlide = dockTarget;
                    UpdateDockBounds();
                    dockAnimating = true;
                }
                if (!_busyCapturing)
                    dockStateChanged = UpdateDockPointerState();
            }

            if (Visible && !_busyCapturing && (dockAnimating || dockStateChanged || _cleaning || rippleActive || hoverActive))
                RenderToScreen();

            // While docked the timer stays alive only to poll the hidden edge hotspot; it does not repaint unless something changes.
            if (!_cleaning && !rippleActive && !hoverActive && !dockAnimating && _dockEdge == DockEdge.None)
                _animTimer.Stop();
        }

        // ------------------------------------------------------------------ screenshot flow

        private enum CaptureOutcome { Cancelled, Selected, Failed }

        private sealed class CaptureWork
        {
            public Bitmap Selected;
            public string Error;
        }

        private async void StartCapture()
        {
            if (_busyCapturing) return;
            _busyCapturing = true;
            _menu.Close();
            _pressed = false;
            _cameraHover = false;
            _hoverTarget = 0f;
            _hover = 0f;
            _dragMoved = false;
            _pressedOnCamera = false;
            _dockHoverIcon = false;
            _dockLeaveUtc = DateTime.MinValue;

            CaptureOutcome outcome = CaptureOutcome.Cancelled;
            CaptureWork work = new CaptureWork();
            try
            {
                Hide();
                await Task.Delay(200);
                try
                {
                    using (Bitmap screen = CaptureOverlay.CaptureVirtualScreen())
                    using (CaptureOverlay overlay = new CaptureOverlay(screen, _u))
                    {
                        if (overlay.ShowDialog() == DialogResult.OK && overlay.SelectedImage != null)
                        {
                            work.Selected = overlay.SelectedImage;
                            overlay.SelectedImage = null;
                            outcome = CaptureOutcome.Selected;
                        }
                    }

                    if (outcome == CaptureOutcome.Selected && work.Selected != null)
                    {
                        using (Bitmap selected = work.Selected)
                        using (ShotEditorForm editor = new ShotEditorForm(selected, _settings, _u))
                            editor.ShowDialog();
                    }
                }
                catch (Exception ex)
                {
                    work.Error = ex.Message;
                    outcome = CaptureOutcome.Failed;
                }
            }
            finally
            {
                _busyCapturing = false;
                if (!IsDisposed)
                {
                    Show();
                    _cameraHover = false;
                    _hoverTarget = 0f;
                    _hover = 0f;
                    RenderToScreen();
                    if (outcome == CaptureOutcome.Failed)
                        ShowToast("截图未完成", work.Error ?? "未知错误");
                    if (_dockEdge != DockEdge.None) StartAnimationIfNeeded();
                }
            }
        }

        // ------------------------------------------------------------------ mouse

        private bool IsInBall(PointF p)
        {
            float dx = p.X - _cx;
            float dy = p.Y - _cy;
            return dx * dx + dy * dy <= (_radius + 2f * _u) * (_radius + 2f * _u);
        }

        private bool IsInCamera(PointF p)
        {
            float dx = p.X - _cameraCenter.X;
            float dy = p.Y - _cameraCenter.Y;
            float r = _cameraRadius + 4f * _u;
            return dx * dx + dy * dy <= r * r;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            PointF p = new PointF(e.X, e.Y);
            if (_dockEdge != DockEdge.None)
            {
                bool revealReady = _dockReveal && _dockSlide > 0.55f;
                bool inIcon = revealReady && IsInDockIconCanvas(p);
                bool inHandle = IsInDockHandleCanvas(p) || IsInDockIconCanvas(p);
                if (!inIcon && !inHandle) return;
                _pressed = true;
                _dragMoved = false;
                _pressedOnCamera = inIcon;
                _suppressDockOnThisDrag = false;
                _downScreen = Cursor.Position;
                _downLocation = Location;
                Capture = true;
                if (!_dockReveal) SetDockRevealed(true);
                return;
            }

            bool inCamera = IsInCamera(p);
            bool inBall = IsInBall(p);
            if (!inCamera && !inBall) return;

            _pressed = true;
            _dragMoved = false;
            _pressedOnCamera = inCamera;
            _suppressDockOnThisDrag = false;
            _downScreen = Cursor.Position;
            _downLocation = Location;
            Capture = true;

            if (_hoverTarget != 0f)
            {
                _hoverTarget = 0f;
                StartAnimationIfNeeded();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = new PointF(e.X, e.Y);

            if (_pressed)
            {
                Point now = Cursor.Position;
                int dx = now.X - _downScreen.X;
                int dy = now.Y - _downScreen.Y;
                int threshold = Math.Max(3, (int)Math.Round(4f * _u));
                if (!_dragMoved && (Math.Abs(dx) >= threshold || Math.Abs(dy) >= threshold))
                {
                    _dragMoved = true;
                    _cameraHover = false;
                    if (_dockEdge != DockEdge.None)
                    {
                        // Pull the orb out of the edge: continue this same drag as a normal ball drag.
                        PullOutFromDock(now);
                        return;
                    }
                    Cursor = Cursors.SizeAll;
                }
                if (_dragMoved)
                {
                    int moveX = now.X - _downScreen.X;
                    int moveY = now.Y - _downScreen.Y;
                    Location = new Point(_downLocation.X + moveX, _downLocation.Y + moveY);
                    RenderToScreen();
                }
                return;
            }

            if (_dockEdge != DockEdge.None)
            {
                bool hoverNow = _dockReveal && _dockSlide > 0.6f && IsInDockIconCanvas(p);
                if (hoverNow != _dockHoverIcon)
                {
                    _dockHoverIcon = hoverNow;
                    Cursor = hoverNow ? Cursors.Hand : Cursors.Default;
                    RenderToScreen();
                }
                return;
            }

            bool inCamera = IsInCamera(p);
            bool inBall = IsInBall(p) || inCamera;
            float target = inBall ? 1f : 0f;
            bool changed = false;
            if (inCamera != _cameraHover)
            {
                _cameraHover = inCamera;
                changed = true;
            }
            if (Math.Abs(target - _hoverTarget) > 0.001f)
            {
                _hoverTarget = target;
                changed = true;
            }

            Cursor cursor = inBall ? Cursors.Hand : Cursors.Default;
            if (Cursor != cursor) Cursor = cursor;

            if (changed) StartAnimationIfNeeded();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            PointF p = new PointF(e.X, e.Y);

            if (e.Button == MouseButtons.Right && !_pressed)
            {
                if (_dockEdge != DockEdge.None)
                {
                    bool onIcon = _dockReveal && _dockSlide > 0.5f && IsInDockIconCanvas(p);
                    bool onHandle = IsInDockHandleCanvas(p);
                    if (onIcon || onHandle)
                    {
                        _dockHoverIcon = false;
                        Cursor = Cursors.Default;
                        SetDockRevealed(true);
                        _menu.Show(Cursor.Position);
                    }
                    return;
                }

                if (IsInBall(p) || IsInCamera(p))
                {
                    _cameraHover = false;
                    _hoverTarget = 0f;
                    StartAnimationIfNeeded();
                    _menu.Show(Cursor.Position);
                }
                return;
            }

            if (e.Button != MouseButtons.Left || !_pressed) return;

            if (_dockEdge != DockEdge.None)
            {
                bool wasDockDrag = _dragMoved;
                bool onDockCamera = _pressedOnCamera;
                _pressed = false;
                _dragMoved = false;
                _pressedOnCamera = false;
                Capture = false;
                if (wasDockDrag) return;
                if (onDockCamera && _dockReveal && _dockSlide > 0.55f)
                {
                    StartCapture();
                }
                else
                {
                    SetDockRevealed(true);
                    Cursor = Cursors.Default;
                }
                return;
            }

            bool wasDrag = _dragMoved;
            bool onCamera = _pressedOnCamera;
            _pressed = false;
            _dragMoved = false;
            _pressedOnCamera = false;
            Capture = false;

            if (wasDrag)
            {
                Screen screen = Screen.FromPoint(Cursor.Position);
                Rectangle clamped = ClampToWorkingArea(Bounds, screen.WorkingArea);
                Bounds = clamped;
                _normalLeft = Left;
                _normalTop = Top;
                bool pulledOut = _suppressDockOnThisDrag;
                _suppressDockOnThisDrag = false;
                if (!pulledOut && TryDockFromBounds(clamped, screen))
                    return;
                SavePosition();
                _hoverTarget = 0f;
                _cameraHover = false;
                RenderToScreen();
                return;
            }

            bool inCamera = IsInCamera(p);
            bool inBall = IsInBall(p) || inCamera;
            _cameraHover = inCamera;
            _hoverTarget = inBall ? 1f : 0f;
            StartAnimationIfNeeded();
            Cursor = inBall ? Cursors.Hand : Cursors.Default;

            if (onCamera) StartCapture();
            else StartOptimize();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_pressed) return;
            if (_dockEdge != DockEdge.None)
            {
                if (_dockHoverIcon)
                {
                    _dockHoverIcon = false;
                    Cursor = Cursors.Default;
                    RenderToScreen();
                }
                if (_dockReveal && _dockLeaveUtc == DateTime.MinValue)
                    _dockLeaveUtc = DateTime.UtcNow;
                return;
            }
            _cameraHover = false;
            if (_hoverTarget != 0f)
            {
                _hoverTarget = 0f;
                StartAnimationIfNeeded();
            }
            Cursor = Cursors.Default;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && _pressed && !_dragMoved)
            {
                _pressed = false;
                _pressedOnCamera = false;
                _cameraHover = false;
                _hoverTarget = 0f;
                StartAnimationIfNeeded();
            }
        }

        // ------------------------------------------------------------------ rendering: orchestration

        private static Color AccentColor(uint load)
        {
            if (load < 60) return Color.FromArgb(53, 224, 193);
            if (load < 80) return Color.FromArgb(255, 200, 87);
            return Color.FromArgb(255, 92, 108);
        }

        private void RenderToScreen()
        {
            if (!Visible || _surfaceBitmap == null || _memDc == IntPtr.Zero || _dibBits == IntPtr.Zero) return;

            using (Graphics g = Graphics.FromImage(_surfaceBitmap))
            {
                g.Clear(Color.FromArgb(0, 0, 0, 0));
                g.CompositingMode = CompositingMode.SourceOver;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                if (_dockEdge == DockEdge.None) DrawBall(g);
                else DrawDocked(g);
            }

            int stride = _pixelSize * 4;
            BitmapData data = _surfaceBitmap.LockBits(new Rectangle(0, 0, _pixelSize, _pixelSize), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                for (int y = 0; y < _pixelSize; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), _rowBuffer, 0, stride);
                    Marshal.Copy(_rowBuffer, 0, IntPtr.Add(_dibBits, y * stride), stride);
                }
            }
            finally
            {
                _surfaceBitmap.UnlockBits(data);
            }

            Native.POINT dst = new Native.POINT();
            dst.X = Left;
            dst.Y = Top;
            Native.SIZE size = new Native.SIZE();
            size.cx = _pixelSize;
            size.cy = _pixelSize;
            Native.POINT src = new Native.POINT();
            src.X = 0;
            src.Y = 0;
            Native.BLENDFUNCTION blend = new Native.BLENDFUNCTION();
            blend.BlendOp = 0;
            blend.BlendFlags = 0;
            blend.SourceConstantAlpha = 255;
            blend.AlphaFormat = 1; // AC_SRC_ALPHA

            Native.UpdateLayeredWindow(Handle, IntPtr.Zero, ref dst, ref size, _memDc, ref src, 0, ref blend, 2 /* ULW_ALPHA */);
        }

        // ------------------------------------------------------------------ rendering: the orb

        private void DrawBall(Graphics g)
        {
            uint load = _memory.LoadPercent;
            if (load > 100) load = 100;
            Color accent = AccentColor(load);
            float lift = _hover * 1.5f * _u;

            // Soft shadow under the orb.
            for (int i = 5; i >= 1; i--)
            {
                float grow = i * 1.4f * _u;
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(14, 0, 0, 0)))
                    g.FillEllipse(sb, _cx - _radius - grow, _cy - _radius - grow + 2.5f * _u,
                        2f * (_radius + grow), 2f * (_radius + grow));
            }

            // Hover halo.
            if (_hover > 0.01f)
            {
                using (Pen halo = new Pen(UiUtil.WithAlpha(accent, (int)(105f * _hover)), (2.0f + 1.4f * _hover) * _u))
                    g.DrawEllipse(halo, _cx - _radius - 1.4f * _u, _cy - _radius - 1.4f * _u,
                        2f * (_radius + 1.4f * _u), 2f * (_radius + 1.4f * _u));
            }

            float cyBall = _cy - lift * 0.25f;

            using (GraphicsPath ballPath = new GraphicsPath())
            {
                ballPath.AddEllipse(_cx - _radius, cyBall - _radius, _radius * 2f, _radius * 2f);
                using (LinearGradientBrush baseBrush = new LinearGradientBrush(
                    new PointF(_cx - _radius, cyBall - _radius),
                    new PointF(_cx + _radius * 0.75f, cyBall + _radius * 1.15f),
                    Color.FromArgb(255, 29, 44, 68), Color.FromArgb(255, 12, 21, 35)))
                {
                    g.FillPath(baseBrush, ballPath);
                }

                GraphicsState state = g.Save();
                g.SetClip(ballPath, CombineMode.Intersect);
                DrawLiquid(g, load, accent, cyBall);
                DrawRipple(g, cyBall);
                DrawHighlight(g, cyBall);
                g.Restore(state);

                using (Pen rim = new Pen(Color.FromArgb(42, 255, 255, 255), 1.2f * _u))
                    g.DrawEllipse(rim, _cx - _radius + 0.7f * _u, cyBall - _radius + 0.7f * _u,
                        _radius * 2f - 1.4f * _u, _radius * 2f - 1.4f * _u);
            }

            // Occupancy ring.
            float ringR = _radius - 5.2f * _u;
            RectangleF ringRect = new RectangleF(_cx - ringR, cyBall - ringR, ringR * 2f, ringR * 2f);
            using (Pen track = new Pen(Color.FromArgb(46, 255, 255, 255), 3.6f * _u))
                g.DrawEllipse(track, ringRect);
            float sweep = 360f * (load / 100f);
            if (sweep > 0.6f)
            {
                using (Pen glow = new Pen(UiUtil.WithAlpha(accent, 58), 8f * _u))
                {
                    glow.StartCap = LineCap.Round;
                    glow.EndCap = LineCap.Round;
                    g.DrawArc(glow, ringRect, -90f, sweep);
                }
                using (Pen arc = new Pen(accent, 4f * _u))
                {
                    arc.StartCap = LineCap.Round;
                    arc.EndCap = LineCap.Round;
                    g.DrawArc(arc, ringRect, -90f, sweep);
                }
            }
            if (_cleaning)
            {
                using (Pen spin = new Pen(Color.FromArgb(225, 255, 255, 255), 2.2f * _u))
                {
                    spin.StartCap = LineCap.Round;
                    spin.EndCap = LineCap.Round;
                    g.DrawArc(spin, ringRect, (_animPhase * 110f) % 360f, 54f);
                }
            }

            // Labels.
            string topText;
            string bigText;
            string bottomText;
            if (_memory.TotalBytes == 0)
            {
                topText = "内存占用";
                bigText = "--";
                bottomText = "正在读取…";
            }
            else
            {
                topText = _cleaning ? "正在加速" : "内存占用";
                bigText = (int)Math.Round((double)load) + "%";
                if (_cleaning)
                {
                    bottomText = "整理内存中…";
                }
                else
                {
                    ulong used = _memory.TotalBytes > _memory.AvailableBytes ? _memory.TotalBytes - _memory.AvailableBytes : 0;
                    bottomText = UiUtil.FormatGb(used) + " / " + UiUtil.FormatGb(_memory.TotalBytes) + " GB";
                }
            }

            float topCenter = cyBall - _radius * 0.43f;
            float bigCenter = cyBall - _radius * 0.05f;
            float bottomCenter = cyBall + _radius * 0.37f;

            DrawCenteredText(g, topText, _topFont, Color.FromArgb(232, 190, 206, 232),
                new RectangleF(_cx - _radius, topCenter - 9f * _u, _radius * 2f, 18f * _u), 1.2f * _u);
            DrawCenteredText(g, bigText, _bigFont, Color.White,
                new RectangleF(_cx - _radius, bigCenter - 21f * _u, _radius * 2f, 42f * _u), 1.6f * _u);
            DrawCenteredText(g, bottomText, _bottomFont, Color.FromArgb(222, 206, 220, 244),
                new RectangleF(_cx - _radius, bottomCenter - 8.5f * _u, _radius * 2f, 17f * _u), 1.1f * _u);

            DrawCameraBadge(g);
        }

        private void DrawLiquid(Graphics g, uint load, Color accent, float cyBall)
        {
            float fill = load / 100f;
            if (fill < 0.045f) fill = 0.045f;
            if (fill > 0.965f) fill = 0.965f;
            float levelY = cyBall + _radius - 2f * _radius * fill;
            float amp = (3.0f + (_cleaning ? 2.4f : 0f) + 1.2f * _hover) * _u;

            int step = Math.Max(2, (int)Math.Round(3f * _u));
            int left = (int)Math.Floor(_cx - _radius - 4f * _u);
            int right = (int)Math.Ceiling(_cx + _radius + 4f * _u);
            int count = (right - left) / step + 1;
            if (count < 2) return;

            PointF[] top = new PointF[count];
            for (int i = 0; i < count; i++)
            {
                float x = left + i * step;
                float nx = (x - _cx) / _u;
                float wave = (float)(Math.Sin(nx * 0.052f + _animPhase) * amp +
                                     Math.Sin(nx * 0.027f - _animPhase * 0.6f) * amp * 0.45f);
                top[i] = new PointF(x, levelY + wave);
            }

            float bottom = cyBall + _radius + 4f * _u;
            Color topColor = Color.FromArgb(155, UiUtil.Darken(accent, 0.42f));
            Color bottomColor = Color.FromArgb(205, accent);

            using (GraphicsPath liquid = new GraphicsPath())
            {
                liquid.AddLine(new PointF(right, bottom), new PointF(left, bottom));
                liquid.AddLines(top);
                liquid.CloseFigure();
                using (LinearGradientBrush fillBrush = new LinearGradientBrush(
                    new PointF(0, levelY - amp), new PointF(0, cyBall + _radius), topColor, bottomColor))
                {
                    g.FillPath(fillBrush, liquid);
                }
            }

            using (Pen crest = new Pen(Color.FromArgb(92, 255, 255, 255), 1.3f * _u))
            {
                crest.StartCap = LineCap.Round;
                crest.EndCap = LineCap.Round;
                g.DrawLines(crest, top);
            }

            if (_cleaning)
            {
                for (int i = 0; i < 12; i++)
                {
                    float t = (_animPhase * 0.11f + i * 0.137f) % 1f;
                    if (t < 0f) t += 1f;
                    float bx = _cx + (float)Math.Sin(i * 2.1f + _animPhase * 1.2f) * _radius * 0.62f;
                    float by = cyBall + _radius - t * 2f * _radius;
                    float br = (1.4f + (i % 3) * 0.7f) * _u;
                    int ba = (int)(88f + 88f * (float)Math.Sin(t * Math.PI));
                    using (SolidBrush bubble = new SolidBrush(Color.FromArgb(ba, 255, 255, 255)))
                        g.FillEllipse(bubble, bx - br, by - br, br * 2f, br * 2f);
                }
            }
        }

        private void DrawHighlight(Graphics g, float cyBall)
        {
            RectangleF hl = new RectangleF(_cx - _radius * 0.70f, cyBall - _radius * 0.88f, _radius * 1.12f, _radius * 0.66f);
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddEllipse(hl);
                using (PathGradientBrush pgb = new PathGradientBrush(path))
                {
                    pgb.CenterPoint = new PointF(_cx - _radius * 0.30f, cyBall - _radius * 0.62f);
                    pgb.CenterColor = Color.FromArgb(58, 255, 255, 255);
                    pgb.SurroundColors = new Color[] { Color.FromArgb(0, 255, 255, 255) };
                    g.FillPath(pgb, path);
                }
            }
        }

        private void DrawRipple(Graphics g, float cyBall)
        {
            if (_rippleStartUtc == DateTime.MinValue) return;
            double t = (DateTime.UtcNow - _rippleStartUtc).TotalSeconds / 0.9;
            if (t < 0 || t >= 1) return;

            float rr = _radius * (0.22f + 0.78f * (float)t);
            int alpha = (int)(150f * (1f - (float)t));
            using (Pen ripple = new Pen(UiUtil.WithAlpha(_rippleColor, alpha), 2.6f * _u))
                g.DrawEllipse(ripple, _cx - rr, cyBall - rr, rr * 2f, rr * 2f);
        }

        private void DrawCenteredText(Graphics g, string text, Font font, Color color, RectangleF rect, float shadowOffset)
        {
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags |= StringFormatFlags.NoWrap;
                if (shadowOffset > 0f)
                {
                    using (SolidBrush shadow = new SolidBrush(Color.FromArgb(108, 0, 0, 0)))
                        g.DrawString(text, font, shadow, new RectangleF(rect.X, rect.Y + shadowOffset, rect.Width, rect.Height), sf);
                }
                using (SolidBrush brush = new SolidBrush(color))
                    g.DrawString(text, font, brush, rect, sf);
            }
        }

        private void DrawDocked(Graphics g)
        {
            if (_dockEdge == DockEdge.None) return;
            uint load = _memory.LoadPercent;
            if (load > 100) load = 100;
            Color accent = AccentColor(load);
            float slide = _dockSlide;
            float thickness = _dockHandleThickness;
            float halfLen = _dockHandleLength * 0.5f;
            float cap = thickness * 0.9f + 5f * _u;
            float tabDepth = thickness + cap;

            // Slim glowing grip that peeks out of the screen edge while the orb is hidden.
            RectangleF tab;
            switch (_dockEdge)
            {
                case DockEdge.Right:
                    tab = new RectangleF(0f, _cy - halfLen, tabDepth, _dockHandleLength);
                    break;
                case DockEdge.Left:
                    tab = new RectangleF(_pixelSize - tabDepth, _cy - halfLen, tabDepth, _dockHandleLength);
                    break;
                case DockEdge.Top:
                    tab = new RectangleF(_cx - halfLen, _pixelSize - tabDepth, _dockHandleLength, tabDepth);
                    break;
                default:
                    tab = new RectangleF(_cx - halfLen, 0f, _dockHandleLength, tabDepth);
                    break;
            }

            int tabAlpha = (int)Math.Round(255f - 85f * slide);
            Color bright = Color.FromArgb(tabAlpha, accent.R, accent.G, accent.B);
            Color deep = Color.FromArgb(tabAlpha, 13, 27, 42);
            Color c1;
            Color c2;
            LinearGradientMode mode;
            switch (_dockEdge)
            {
                case DockEdge.Right:
                    c1 = bright; c2 = deep; mode = LinearGradientMode.Horizontal;
                    break;
                case DockEdge.Left:
                    c1 = deep; c2 = bright; mode = LinearGradientMode.Horizontal;
                    break;
                case DockEdge.Top:
                    c1 = deep; c2 = bright; mode = LinearGradientMode.Vertical;
                    break;
                default:
                    c1 = bright; c2 = deep; mode = LinearGradientMode.Vertical;
                    break;
            }

            float tabRadius = Math.Min(tab.Width, tab.Height) / 2f;
            float grow = 2.4f * _u;
            RectangleF halo = RectangleF.Inflate(tab, grow, grow);
            using (SolidBrush glow = new SolidBrush(Color.FromArgb((int)(46f * tabAlpha / 255f), accent)))
            using (GraphicsPath haloPath = UiUtil.RoundedRect(halo, Math.Min(halo.Width, halo.Height) / 2f))
                g.FillPath(glow, haloPath);
            using (GraphicsPath tabPath = UiUtil.RoundedRect(tab, tabRadius))
            {
                using (LinearGradientBrush body = new LinearGradientBrush(tab, c1, c2, mode))
                    g.FillPath(body, tabPath);
                using (Pen border = new Pen(Color.FromArgb((int)(150f * tabAlpha / 255f), 240, 252, 255), 1f * _u))
                    g.DrawPath(border, tabPath);
            }

            // Once the grip is hovered the orb slides back on screen and this camera button appears.
            if (slide > 0.02f)
            {
                PointF c = DockIconCanvasCenter();
                float appear = Math.Min(1f, slide / 0.5f);
                float br = _dockButtonRadius * (0.9f + 0.1f * appear) * (_dockHoverIcon ? 1.08f : 1f);

                float haloGrow = (3.5f + 3f * appear) * _u;
                using (SolidBrush haloBrush = new SolidBrush(Color.FromArgb((int)(52f * appear), accent)))
                    g.FillEllipse(haloBrush, c.X - br - haloGrow, c.Y - br - haloGrow, 2f * (br + haloGrow), 2f * (br + haloGrow));
                using (SolidBrush shadow = new SolidBrush(Color.FromArgb((int)(115f * appear), 0, 0, 0)))
                    g.FillEllipse(shadow, c.X - br, c.Y - br + 2.2f * _u, br * 2f, br * 2f);

                Color top = _dockHoverIcon ? Color.FromArgb(255, 27, 54, 78) : Color.FromArgb(252, 17, 33, 53);
                Color bottom = _dockHoverIcon ? Color.FromArgb(255, 12, 28, 46) : Color.FromArgb(252, 8, 16, 29);
                RectangleF brRect = new RectangleF(c.X - br - 1f, c.Y - br - 1f, br * 2f + 2f, br * 2f + 2f);
                using (LinearGradientBrush fill = new LinearGradientBrush(brRect, top, bottom, LinearGradientMode.Vertical))
                    g.FillEllipse(fill, c.X - br, c.Y - br, br * 2f, br * 2f);

                Color borderColor = _dockHoverIcon ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(225, 255, 255, 255);
                using (Pen border = new Pen(borderColor, (_dockHoverIcon ? 1.9f : 1.3f) * _u))
                    g.DrawEllipse(border, c.X - br, c.Y - br, br * 2f, br * 2f);

                float s = _u * br / _cameraRadius;
                Color iconColor = Color.FromArgb(248, 246, 250, 255);
                DrawCameraGlyph(g, c.X, c.Y, s, iconColor, Color.FromArgb(255, 13, 27, 45));
            }
        }

        private static void DrawCameraGlyph(Graphics g, float bx, float by, float s, Color iconColor, Color badgeFill)
        {
            using (SolidBrush white = new SolidBrush(iconColor))
            {
                UiUtil.FillRoundedRect(g, iconColor, new RectangleF(bx - 4.2f * s, by - 7.6f * s, 8.2f * s, 4.4f * s), 1.6f * s);
                UiUtil.FillRoundedRect(g, iconColor, new RectangleF(bx - 8.2f * s, by - 4.9f * s, 16.4f * s, 11.4f * s), 2.8f * s);
                using (SolidBrush hole = new SolidBrush(badgeFill))
                    g.FillEllipse(hole, bx - 3.5f * s, by - 2.2f * s, 7.0f * s, 7.0f * s);
                g.FillEllipse(white, bx - 1.3f * s, by - 0.3f * s, 2.6f * s, 2.6f * s);
            }
        }

        private void DrawCameraBadge(Graphics g)
        {
            float br = _cameraRadius * (_cameraHover ? 1.08f : 1f);
            float bx = _cameraCenter.X;
            float by = _cameraCenter.Y;

            using (SolidBrush shadow = new SolidBrush(Color.FromArgb(95, 0, 0, 0)))
                g.FillEllipse(shadow, bx - br - 0.6f * _u, by - br + 1.6f * _u, (br + 0.6f * _u) * 2f, (br + 0.6f * _u) * 2f);

            Color badgeFill = _cameraHover ? Color.FromArgb(255, 26, 40, 62) : Color.FromArgb(248, 13, 24, 40);
            using (SolidBrush fill = new SolidBrush(badgeFill))
                g.FillEllipse(fill, bx - br, by - br, br * 2f, br * 2f);

            Color borderColor = _cameraHover ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(205, 255, 255, 255);
            using (Pen border = new Pen(borderColor, (_cameraHover ? 1.8f : 1.3f) * _u))
                g.DrawEllipse(border, bx - br, by - br, br * 2f, br * 2f);

            float s = _u * br / _cameraRadius;
            Color iconColor = Color.FromArgb(248, 246, 250, 255);
            DrawCameraGlyph(g, bx, by, s, iconColor, badgeFill);
        }

        // ------------------------------------------------------------------ dark menu renderer

        private sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
        {
            private static readonly Color MenuBg = Color.FromArgb(23, 29, 42);
            private static readonly Color SelectedBg = Color.FromArgb(42, 58, 86);
            private static readonly Color BorderColor = Color.FromArgb(54, 66, 88);

            public DarkMenuRenderer()
            {
                RoundedEdges = false;
            }

            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                using (SolidBrush b = new SolidBrush(MenuBg))
                    e.Graphics.FillRectangle(b, e.AffectedBounds);
            }

            protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
            {
                using (SolidBrush b = new SolidBrush(MenuBg))
                    e.Graphics.FillRectangle(b, e.AffectedBounds);
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                using (Pen p = new Pen(BorderColor, 1f))
                    e.Graphics.DrawRectangle(p, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                Rectangle bounds = new Rectangle(Point.Empty, e.Item.Size);
                if (e.Item.Enabled && e.Item.Selected)
                {
                    using (SolidBrush b = new SolidBrush(SelectedBg))
                        e.Graphics.FillRectangle(b, bounds);
                }
                else
                {
                    using (SolidBrush b = new SolidBrush(MenuBg))
                        e.Graphics.FillRectangle(b, bounds);
                }
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                if (!e.Item.Enabled) e.TextColor = Color.FromArgb(116, 131, 156);
                else if (e.Item.Selected) e.TextColor = Color.White;
                else e.TextColor = Color.FromArgb(218, 227, 242);
                base.OnRenderItemText(e);
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                Rectangle r = e.Item.ContentRectangle;
                using (Pen p = new Pen(Color.FromArgb(48, 59, 80), 1f))
                    e.Graphics.DrawLine(p, r.Left + 8, r.Top + r.Height / 2, r.Right - 8, r.Top + r.Height / 2);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = Color.FromArgb(160, 175, 198);
                base.OnRenderArrow(e);
            }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                RectangleF r = e.ImageRectangle;
                if (r.Width <= 0f || r.Height <= 0f) return;
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (Pen p = new Pen(Color.FromArgb(100, 231, 201), 2f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    p.LineJoin = LineJoin.Round;
                    PointF a = new PointF(r.Left + r.Width * 0.16f, r.Top + r.Height * 0.52f);
                    PointF b = new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.76f);
                    PointF c = new PointF(r.Left + r.Width * 0.86f, r.Top + r.Height * 0.24f);
                    g.DrawLines(p, new PointF[] { a, b, c });
                }
            }
        }
    }
}
