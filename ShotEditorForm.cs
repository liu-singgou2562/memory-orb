using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MemoryOrb
{
    /// <summary>Borderless screenshot preview/annotation window (rectangle, arrow, brush, mosaic, text).</summary>
    internal sealed class ShotEditorForm : Form
    {
        private const int ActRect = 1;
        private const int ActArrow = 2;
        private const int ActBrush = 3;
        private const int ActMosaic = 4;
        private const int ActText = 5;
        private const int ActUndo = 6;
        private const int ActCopy = 7;
        private const int ActSave = 8;
        private const int ActClose = 9;
        private const int ActColorBase = 100;

        private enum Tool
        {
            Rect = ActRect,
            Arrow = ActArrow,
            Brush = ActBrush,
            Mosaic = ActMosaic,
            Text = ActText
        }

        private static readonly Color[] PaletteColors = new Color[]
        {
            Color.FromArgb(255, 69, 58),    // red
            Color.FromArgb(255, 214, 10),   // yellow
            Color.FromArgb(48, 209, 88),    // green
            Color.FromArgb(10, 132, 255),   // blue
            Color.FromArgb(255, 255, 255)   // white
        };

        private readonly Bitmap _image;
        private readonly AppSettings _settings;
        private readonly float _u;
        private readonly float _barH;
        private readonly float _statusH;
        private readonly float _pad;
        private readonly string _defaultStatus = "1-5 切换工具 · Ctrl+C 复制 · Ctrl+S 保存 · Ctrl+Z 撤销 · Esc 关闭";
        private readonly List<Annotation> _annotations = new List<Annotation>();
        private readonly Font _barFont;
        private readonly Font _boldBarFont;
        private readonly Font _statusFont;
        private readonly System.Windows.Forms.Timer _statusTimer;
        private readonly List<BarItem> _items = new List<BarItem>();

        private Tool _tool = Tool.Rect;
        private Color _color = PaletteColors[0];
        private float _scale = 1f;
        private RectangleF _viewport;
        private float _minWidth;

        private int _hoverAction = int.MinValue;
        private bool _dragging;
        private PointF _startImg;
        private PointF _currentImg;
        private BrushAnnotation _liveBrush;

        private bool _movingWindow;
        private Point _moveStartScreen;
        private Point _moveStartLocation;

        private string _statusText;
        private bool _statusError;
        private bool _clipboardSynced;

        /// <summary>是否已把当前成图（含最新标注）成功写入剪贴板。</summary>
        public bool ClipboardSynced
        {
            get { return _clipboardSynced; }
        }

        private string IdleStatusText
        {
            get
            {
                return (_clipboardSynced ? "已自动复制，可直接粘贴 · " : "剪贴板未同步，按 Ctrl+C 重试 · ") + _defaultStatus;
            }
        }

        public ShotEditorForm(Bitmap image, AppSettings settings, float u)
        {
            _image = image;
            _settings = settings;
            _u = u;
            _barH = 44f * u;
            _statusH = 26f * u;
            _pad = 14f * u;
            _statusText = "正在准备截图…";

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            Text = "MemoryOrb 截图";
            BackColor = Color.FromArgb(15, 18, 24);
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            _barFont = UiUtil.Font(13f * u, FontStyle.Regular);
            _boldBarFont = UiUtil.Font(13f * u, FontStyle.Bold);
            _statusFont = UiUtil.Font(10.5f * u, FontStyle.Regular);

            _statusTimer = new System.Windows.Forms.Timer();
            _statusTimer.Tick += OnStatusTimerTick;

            // First measure the toolbar so that the window is wide enough for every control.
            float minWidth;
            using (Bitmap scratch = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(scratch))
                BuildLayout(20000f, out minWidth, false, g);
            _minWidth = minWidth;

            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            float maxW = Math.Max(360f * u, wa.Width - 40f * u);
            float maxH = Math.Max(220f * u, wa.Height - 40f * u);
            float availW = Math.Max(40f * u, maxW - 2f * _pad);
            float availH = Math.Max(40f * u, maxH - _barH - _statusH - 2f * _pad);
            _scale = Math.Min(1f, Math.Min(availW / image.Width, availH / image.Height));
            if (_scale < 0.02f) _scale = 0.02f;

            int viewW = Math.Max(1, (int)Math.Round(image.Width * _scale));
            int viewH = Math.Max(1, (int)Math.Round(image.Height * _scale));
            int winW = (int)Math.Ceiling(Math.Min(maxW, Math.Max(_minWidth, viewW + 2f * _pad)));
            int winH = (int)Math.Ceiling(Math.Min(maxH, _barH + _statusH + viewH + 2f * _pad));
            int left = wa.Left + (wa.Width - winW) / 2;
            int top = wa.Top + (wa.Height - winH) / 2;
            Bounds = new Rectangle(left, top, winW, winH);

            float canvasH = Height - _barH - _statusH;
            _viewport = new RectangleF(
                (float)Math.Floor((Width - viewW) / 2f),
                (float)Math.Floor(_barH + (canvasH - viewH) / 2f),
                viewW, viewH);

            using (Bitmap scratch2 = new Bitmap(1, 1))
            using (Graphics g2 = Graphics.FromImage(scratch2))
            {
                float ignored;
                BuildLayout(Width, out ignored, true, g2);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.TryRoundCorners(Handle);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // 选区确认后立即自动复制：不标注、直接关闭编辑器也能马上粘贴。
            AutoCopyOnOpen();
        }

        // ------------------------------------------------------------------ layout

        private sealed class BarItem
        {
            public RectangleF Bounds;
            public string Text;
            public int Kind;       // 1 = button, 2 = color swatch, 3 = separator
            public int Action;
            public int ColorIndex;
        }

        private void AddTextButton(List<BarItem> list, Graphics g, string text, int action, ref float x, float y, float h)
        {
            SizeF sz = g.MeasureString(text, _barFont, 1000, StringFormat.GenericTypographic);
            float w = (float)Math.Ceiling(sz.Width) + 22f * _u;
            BarItem item = new BarItem();
            item.Bounds = new RectangleF(x, y, w, h);
            item.Kind = 1;
            item.Text = text;
            item.Action = action;
            list.Add(item);
            x += w + 4f * _u;
        }

        private void AddSeparator(List<BarItem> list, ref float x, float y, float h)
        {
            BarItem item = new BarItem();
            item.Kind = 3;
            item.Bounds = new RectangleF(x, y, 10f * _u, h);
            list.Add(item);
            x += 12f * _u;
        }

        private void BuildLayout(float width, out float minWidth, bool commit, Graphics g)
        {
            List<BarItem> list = new List<BarItem>();
            float x = 12f * _u;
            float y = 7f * _u;
            float h = _barH - 14f * _u;

            AddTextButton(list, g, "矩形", ActRect, ref x, y, h);
            AddTextButton(list, g, "箭头", ActArrow, ref x, y, h);
            AddTextButton(list, g, "画笔", ActBrush, ref x, y, h);
            AddTextButton(list, g, "马赛克", ActMosaic, ref x, y, h);
            AddTextButton(list, g, "文字", ActText, ref x, y, h);
            AddSeparator(list, ref x, y, h);
            AddTextButton(list, g, "撤销", ActUndo, ref x, y, h);
            AddSeparator(list, ref x, y, h);

            float swatchW = 24f * _u;
            for (int i = 0; i < PaletteColors.Length; i++)
            {
                BarItem item = new BarItem();
                item.Bounds = new RectangleF(x, y, swatchW, h);
                item.Kind = 2;
                item.Action = ActColorBase + i;
                item.ColorIndex = i;
                list.Add(item);
                x += swatchW;
            }

            x += 4f * _u;
            AddSeparator(list, ref x, y, h);
            AddTextButton(list, g, "复制", ActCopy, ref x, y, h);
            AddTextButton(list, g, "保存", ActSave, ref x, y, h);

            float closeW = 34f * _u;
            BarItem close = new BarItem();
            close.Bounds = new RectangleF(width - 8f * _u - closeW, y, closeW, h);
            close.Kind = 1;
            close.Text = "×";
            close.Action = ActClose;
            list.Add(close);

            minWidth = x + closeW + 20f * _u;
            if (commit)
            {
                _items.Clear();
                _items.AddRange(list);
            }
        }

        private BarItem HitItem(Point p)
        {
            foreach (BarItem item in _items)
            {
                if (item.Kind == 3) continue;
                if (item.Bounds.Contains(p)) return item;
            }
            return null;
        }

        // ------------------------------------------------------------------ painting

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Color.FromArgb(15, 18, 24));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;

            // Screenshot preview.
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            if (Math.Abs(_scale - 1f) < 0.0001f)
            {
                g.DrawImageUnscaled(_image, (int)Math.Round(_viewport.X), (int)Math.Round(_viewport.Y));
            }
            else
            {
                RectangleF src = new RectangleF(0, 0, _image.Width, _image.Height);
                g.DrawImage(_image, _viewport, src, GraphicsUnit.Pixel);
            }

            // Annotations clipped to the image area.
            GraphicsState state = g.Save();
            g.SetClip(_viewport);
            foreach (Annotation annotation in _annotations)
                annotation.Draw(g, _viewport, _scale, _image);
            if (_liveBrush != null)
                _liveBrush.Draw(g, _viewport, _scale, _image);
            if (_dragging && _tool != Tool.Brush)
            {
                Annotation live = CreateLiveAnnotation();
                if (live != null) live.Draw(g, _viewport, _scale, _image);
            }
            g.Restore(state);

            // Image frame.
            using (Pen frame = new Pen(Color.FromArgb(64, 82, 110), Math.Max(1f, _u)))
                g.DrawRectangle(frame, _viewport.X - 0.5f, _viewport.Y - 0.5f, _viewport.Width + 1f, _viewport.Height + 1f);

            DrawToolbar(g);
            DrawStatus(g);
        }

        private void DrawToolbar(Graphics g)
        {
            RectangleF bar = new RectangleF(0, 0, Width, _barH);
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(23, 28, 38)))
                g.FillRectangle(bg, bar);
            using (Pen line = new Pen(Color.FromArgb(44, 54, 74), Math.Max(1f, _u)))
                g.DrawLine(line, 0, _barH - 0.5f, Width, _barH - 0.5f);

            using (StringFormat centered = new StringFormat())
            using (SolidBrush activeText = new SolidBrush(Color.White))
            using (SolidBrush normalText = new SolidBrush(Color.FromArgb(212, 220, 236)))
            using (SolidBrush disabledText = new SolidBrush(Color.FromArgb(88, 99, 122)))
            {
                centered.Alignment = StringAlignment.Center;
                centered.LineAlignment = StringAlignment.Center;

                foreach (BarItem item in _items)
                {
                    if (item.Kind == 3)
                    {
                        using (Pen sep = new Pen(Color.FromArgb(54, 65, 88), Math.Max(1f, _u)))
                            g.DrawLine(sep, item.Bounds.X + item.Bounds.Width / 2f, item.Bounds.Y + 8f * _u,
                                item.Bounds.X + item.Bounds.Width / 2f, item.Bounds.Bottom - 8f * _u);
                        continue;
                    }

                    bool hover = item.Action == _hoverAction;

                    if (item.Kind == 2)
                    {
                        float cx = item.Bounds.X + item.Bounds.Width / 2f;
                        float cy = item.Bounds.Y + item.Bounds.Height / 2f;
                        float r = 6.6f * _u;
                        if (hover)
                        {
                            using (SolidBrush hb = new SolidBrush(Color.FromArgb(46, 56, 76)))
                                g.FillEllipse(hb, cx - 11f * _u, cy - 11f * _u, 22f * _u, 22f * _u);
                        }
                        if (PaletteColors[item.ColorIndex].ToArgb() == _color.ToArgb())
                        {
                            using (Pen ring = new Pen(Color.FromArgb(238, 244, 255), 1.6f * _u))
                                g.DrawEllipse(ring, cx - r - 2.8f * _u, cy - r - 2.8f * _u, (r + 2.8f * _u) * 2f, (r + 2.8f * _u) * 2f);
                        }
                        using (SolidBrush sw = new SolidBrush(PaletteColors[item.ColorIndex]))
                            g.FillEllipse(sw, cx - r, cy - r, r * 2f, r * 2f);
                        using (Pen edge = new Pen(Color.FromArgb(70, 0, 0, 0), Math.Max(1f, _u)))
                            g.DrawEllipse(edge, cx - r, cy - r, r * 2f, r * 2f);
                        continue;
                    }

                    bool isTool = item.Action >= ActRect && item.Action <= ActText;
                    bool active = isTool && (int)_tool == item.Action;
                    bool disabled = item.Action == ActUndo && _annotations.Count == 0;

                    if (hover && !disabled)
                    {
                        Color fill = item.Action == ActClose ? Color.FromArgb(196, 62, 66) : Color.FromArgb(43, 54, 74);
                        UiUtil.FillRoundedRect(g, fill, item.Bounds, 7f * _u);
                    }
                    if (active)
                        UiUtil.FillRoundedRect(g, Color.FromArgb(47, 107, 255), item.Bounds, 7f * _u);

                    SolidBrush textBrush = disabled ? disabledText : (active || (hover && item.Action == ActClose) ? activeText : normalText);
                    Font font = active ? _boldBarFont : _barFont;
                    g.DrawString(item.Text, font, textBrush, item.Bounds, centered);
                }
            }
        }

        private void DrawStatus(Graphics g)
        {
            float y = Height - _statusH;
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(18, 23, 33)))
                g.FillRectangle(bg, 0, y, Width, _statusH);
            using (Pen line = new Pen(Color.FromArgb(38, 47, 65), Math.Max(1f, _u)))
                g.DrawLine(line, 0, y + 0.5f, Width, y + 0.5f);

            RectangleF textRect = new RectangleF(14f * _u, y, Width - 28f * _u, _statusH);
            using (StringFormat sf = new StringFormat())
            using (SolidBrush brush = new SolidBrush(_statusError ? Color.FromArgb(255, 126, 116) : Color.FromArgb(143, 157, 181)))
            {
                sf.Alignment = StringAlignment.Near;
                sf.LineAlignment = StringAlignment.Center;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(_statusText ?? "", _statusFont, brush, textRect, sf);
            }
        }

        // ------------------------------------------------------------------ status

        private void SetStatus(string text, bool error)
        {
            _statusText = text;
            _statusError = error;
            _statusTimer.Stop();
            _statusTimer.Interval = error ? 4800 : 3000;
            _statusTimer.Start();
            Invalidate(new Rectangle(0, (int)Math.Floor(Height - _statusH), Width, (int)Math.Ceiling(_statusH)));
        }

        private void OnStatusTimerTick(object sender, EventArgs e)
        {
            _statusTimer.Stop();
            _statusText = IdleStatusText;
            _statusError = !_clipboardSynced;
            Invalidate(new Rectangle(0, (int)Math.Floor(Height - _statusH), Width, (int)Math.Ceiling(_statusH)));
        }

        // ------------------------------------------------------------------ coordinate helpers

        private PointF ToImage(Point p)
        {
            return new PointF((p.X - _viewport.X) / _scale, (p.Y - _viewport.Y) / _scale);
        }

        private PointF ToImageClamped(Point p)
        {
            PointF f = ToImage(p);
            float maxX = Math.Max(0f, _image.Width);
            float maxY = Math.Max(0f, _image.Height);
            return new PointF(Math.Max(0f, Math.Min(maxX, f.X)), Math.Max(0f, Math.Min(maxY, f.Y)));
        }

        private static RectangleF NormalizeRect(PointF a, PointF b)
        {
            float x = Math.Min(a.X, b.X);
            float y = Math.Min(a.Y, b.Y);
            return new RectangleF(x, y, Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
        }

        private static float Distance(PointF a, PointF b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        // ------------------------------------------------------------------ input: toolbar / window

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            if (e.Y < _barH)
            {
                BarItem hit = HitItem(e.Location);
                if (hit != null)
                {
                    HandleAction(hit.Action);
                }
                else
                {
                    _movingWindow = true;
                    _moveStartScreen = Cursor.Position;
                    _moveStartLocation = Location;
                    Capture = true;
                }
                return;
            }

            if (e.Y >= Height - _statusH)
            {
                _movingWindow = true;
                _moveStartScreen = Cursor.Position;
                _moveStartLocation = Location;
                Capture = true;
                return;
            }

            if (!_viewport.Contains(e.Location)) return;
            PointF img = ToImage(e.Location);

            if (_tool == Tool.Text)
            {
                OpenTextDialog(img);
                return;
            }

            _dragging = true;
            _startImg = img;
            _currentImg = img;
            if (_tool == Tool.Brush)
                _liveBrush = new BrushAnnotation(_color, 3f / _scale, _startImg);
            Capture = true;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (_movingWindow)
            {
                Point now = Cursor.Position;
                Location = new Point(_moveStartLocation.X + now.X - _moveStartScreen.X,
                    _moveStartLocation.Y + now.Y - _moveStartScreen.Y);
                return;
            }

            if (_dragging)
            {
                PointF img = ToImageClamped(e.Location);
                if (_tool == Tool.Brush)
                {
                    if (_liveBrush != null)
                    {
                        PointF last = _liveBrush.Points[_liveBrush.Points.Count - 1];
                        if (Distance(last, img) >= 0.7f / _scale) _liveBrush.Points.Add(img);
                    }
                }
                else
                {
                    _currentImg = img;
                }
                Invalidate();
                return;
            }

            int hover = int.MinValue;
            if (e.Y < _barH)
            {
                BarItem hit = HitItem(e.Location);
                if (hit != null) hover = hit.Action;
            }
            if (hover != _hoverAction)
            {
                _hoverAction = hover;
                Invalidate(new Rectangle(0, 0, Width, (int)Math.Ceiling(_barH)));
            }

            if (e.Y < _barH || e.Y >= Height - _statusH || !_viewport.Contains(e.Location))
                Cursor = Cursors.Default;
            else
                Cursor = Cursors.Cross;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);

            if (_movingWindow)
            {
                _movingWindow = false;
                Capture = false;
                return;
            }

            if (!_dragging || e.Button != MouseButtons.Left) return;
            _dragging = false;
            Capture = false;
            PointF end = ToImageClamped(e.Location);
            _currentImg = end;

            Annotation annotation = null;
            if (_tool == Tool.Brush)
            {
                if (_liveBrush != null)
                {
                    _liveBrush.Points.Add(end);
                    if (_liveBrush.Points.Count >= 2) annotation = _liveBrush;
                    _liveBrush = null;
                }
            }
            else
            {
                RectangleF r = NormalizeRect(_startImg, end);
                if (_tool == Tool.Rect)
                {
                    if (r.Width >= 2f && r.Height >= 2f)
                        annotation = new RectAnnotation(_color, r, 2.6f / _scale);
                }
                else if (_tool == Tool.Arrow)
                {
                    if (Distance(_startImg, end) >= 4f)
                        annotation = new ArrowAnnotation(_color, _startImg, end, 3f / _scale);
                }
                else if (_tool == Tool.Mosaic)
                {
                    if (r.Width >= 4f && r.Height >= 4f)
                        annotation = new MosaicAnnotation(r, Math.Max(6f, 12f / _scale));
                }
            }

            if (annotation != null)
            {
                _annotations.Add(annotation);
                Invalidate();
                // 标注后的成图要立刻成为可粘贴内容，而不是停留在未标注的原图。
                SyncClipboardAfterEdit();
                return;
            }
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverAction != int.MinValue)
            {
                _hoverAction = int.MinValue;
                Invalidate(new Rectangle(0, 0, Width, (int)Math.Ceiling(_barH)));
            }
        }

        private Annotation CreateLiveAnnotation()
        {
            RectangleF r = NormalizeRect(_startImg, _currentImg);
            if (_tool == Tool.Rect) return new RectAnnotation(_color, r, 2.6f / _scale);
            if (_tool == Tool.Arrow) return new ArrowAnnotation(_color, _startImg, _currentImg, 3f / _scale);
            if (_tool == Tool.Mosaic) return new MosaicAnnotation(r, Math.Max(6f, 12f / _scale));
            return null;
        }

        private void HandleAction(int action)
        {
            if (action >= ActRect && action <= ActText)
            {
                _tool = (Tool)action;
                _liveBrush = null;
                _dragging = false;
                Invalidate(new Rectangle(0, 0, Width, (int)Math.Ceiling(_barH)));
                return;
            }
            if (action >= ActColorBase && action < ActColorBase + PaletteColors.Length)
            {
                _color = PaletteColors[action - ActColorBase];
                Invalidate(new Rectangle(0, 0, Width, (int)Math.Ceiling(_barH)));
                return;
            }
            if (action == ActUndo) { Undo(); return; }
            if (action == ActCopy) { CopyToClipboard(); return; }
            if (action == ActSave) { SaveToFile(); return; }
            if (action == ActClose) { Close(); return; }
        }

        // ------------------------------------------------------------------ text tool

        private void OpenTextDialog(PointF imagePoint)
        {
            using (TextInputDialog dialog = new TextInputDialog(_u))
            {
                dialog.Location = new Point(Left + (Width - dialog.Width) / 2, Top + (Height - dialog.Height) / 2);
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    string text = dialog.Value.Trim();
                    if (text.Length > 0)
                    {
                        _annotations.Add(new TextAnnotation(text, _color, imagePoint, 22f / _scale));
                        Invalidate();
                        SyncClipboardAfterEdit();
                    }
                }
            }
        }

        // ------------------------------------------------------------------ actions

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.C)) { CopyToClipboard(); return true; }
            if (keyData == (Keys.Control | Keys.S)) { SaveToFile(); return true; }
            if (keyData == (Keys.Control | Keys.Z)) { Undo(); return true; }
            if (keyData == Keys.Escape) { Close(); return true; }
            if (keyData >= Keys.D1 && keyData <= Keys.D5)
            {
                _tool = (Tool)((int)(keyData - Keys.D1) + 1);
                _liveBrush = null;
                _dragging = false;
                Invalidate(new Rectangle(0, 0, Width, (int)Math.Ceiling(_barH)));
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void Undo()
        {
            if (_annotations.Count == 0)
            {
                SetStatus("没有可撤销的标注", false);
                return;
            }
            _annotations.RemoveAt(_annotations.Count - 1);
            Invalidate();
            SyncClipboardAfterEdit();
        }

        private Bitmap RenderExport()
        {
            Bitmap output = new Bitmap(_image.Width, _image.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(output))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.DrawImageUnscaled(_image, 0, 0);
                RectangleF view = new RectangleF(0, 0, _image.Width, _image.Height);
                foreach (Annotation annotation in _annotations)
                    annotation.Draw(g, view, 1f, _image);
            }
            return output;
        }

        // ------------------------------------------------------------------ clipboard

        private void AutoCopyOnOpen()
        {
            string error;
            _clipboardSynced = TryCopyCurrentToClipboard(false, out error);
            if (_clipboardSynced)
                SetStatus("已自动复制到剪贴板，可直接粘贴", false);
            else
                SetStatus("自动复制失败：" + error + "，可按 Ctrl+C 重试", true);
        }

        private void SyncClipboardAfterEdit()
        {
            string error;
            _clipboardSynced = TryCopyCurrentToClipboard(false, out error);
            if (_clipboardSynced)
                SetStatus("已更新剪贴板，现在粘贴就是最新标注图", false);
            else
                SetStatus("剪贴板同步失败：" + error + "，请按 Ctrl+C 重试", true);
        }

        private void CopyToClipboard()
        {
            string error;
            _clipboardSynced = TryCopyCurrentToClipboard(true, out error);
            if (_clipboardSynced)
                SetStatus("已复制到剪贴板（含最新标注），可直接粘贴", false);
            else
                SetStatus("复制失败：" + error, true);
        }

        /// <summary>把当前成图（底图 + 全部标注）按 1:1 像素写入剪贴板，失败时重试几次以避开短暂的剪贴板占用。</summary>
        private bool TryCopyCurrentToClipboard(bool userInitiated, out string error)
        {
            error = null;
            int attempts = userInitiated ? 5 : 3;
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                try
                {
                    using (Bitmap export = RenderExport())
                    {
                        Clipboard.SetImage(export);
                    }
                    LogEditor("clipboard updated; annotations=" + _annotations.Count + "; size=" + _image.Width + "x" + _image.Height);
                    return true;
                }
                catch (ExternalException ex)
                {
                    error = "剪贴板正被其他程序占用";
                    LogEditor("clipboard busy; attempt=" + (attempt + 1) + "; " + ex.Message);
                    if (attempt + 1 < attempts) Thread.Sleep(60);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    LogEditor("clipboard failed :: " + ex);
                    return false;
                }
            }
            return false;
        }

        private void SaveToFile()
        {
            string error = null;
            LogEditor("-- save request; user=" + Environment.UserName +
                      "; config=" + AppSettings.ConfigDir +
                      "; saveDir=" + _settings.GetSaveDir() +
                      "; pictures=" + Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) +
                      "; local=" + Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) +
                      "; temp=" + Path.GetTempPath());
            string[] candidates = new string[]
            {
                _settings.GetSaveDir(),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MemoryOrb", "Screenshots"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Screenshots"),
                Path.Combine(Path.GetTempPath(), "MemoryOrb")
            };
            HashSet<string> tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                string directory = candidate;
                try { directory = Path.GetFullPath(candidate); }
                catch { }
                if (!tried.Add(directory)) continue;
                string path = TrySave(directory, out error);
                if (path != null)
                {
                    // 保存通常意味着这张图要交付；若之前剪贴板被占用，这里再补一次自动复制。
                    if (!_clipboardSynced)
                    {
                        string copyError;
                        _clipboardSynced = TryCopyCurrentToClipboard(false, out copyError);
                    }
                    SetStatus("已保存：" + Path.GetFileName(path) + (_clipboardSynced ? " · 已复制到剪贴板" : " · 剪贴板同步失败，可按 Ctrl+C 重试"), !_clipboardSynced);
                    return;
                }
            }
            SetStatus("保存失败：" + (error ?? "没有可写的目录"), true);
        }

        private string TrySave(string directory, out string error)
        {
            error = null;
            string path = null;
            try
            {
                Directory.CreateDirectory(directory);
                string baseName = "Screenshot_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
                path = Path.Combine(directory, baseName + ".png");
                int n = 2;
                while (File.Exists(path))
                {
                    path = Path.Combine(directory, baseName + "_" + n + ".png");
                    n++;
                }
                using (Bitmap export = RenderExport())
                    export.Save(path, ImageFormat.Png);
                LogEditor("saved " + path);
                return path;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                LogEditor("save failed path=" + (path ?? directory) + " :: " + ex);
                return null;
            }
        }

        private static void LogEditor(string message)
        {
            try
            {
                File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor.log"),
                    "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + message + Environment.NewLine,
                    new System.Text.UTF8Encoding(false));
            }
            catch
            {
                // Diagnostics must never interfere with editing or saving.
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _statusTimer.Stop();
            _statusTimer.Dispose();
            _barFont.Dispose();
            _boldBarFont.Dispose();
            _statusFont.Dispose();
            base.OnFormClosed(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 关闭前若因剪贴板短暂被占用导致最新标注未同步，再静默补一次；失败也不阻拦关闭。
            if (!_clipboardSynced)
            {
                string ignored;
                _clipboardSynced = TryCopyCurrentToClipboard(false, out ignored);
            }
            base.OnFormClosing(e);
        }

        // ------------------------------------------------------------------ annotations

        private abstract class Annotation
        {
            public abstract void Draw(Graphics g, RectangleF view, float scale, Bitmap baseImage);

            protected static PointF Map(PointF p, RectangleF view, float scale)
            {
                return new PointF(view.X + p.X * scale, view.Y + p.Y * scale);
            }

            protected static RectangleF Map(RectangleF r, RectangleF view, float scale)
            {
                return new RectangleF(view.X + r.X * scale, view.Y + r.Y * scale, r.Width * scale, r.Height * scale);
            }
        }

        private sealed class RectAnnotation : Annotation
        {
            private readonly Color _color;
            private readonly RectangleF _rect;
            private readonly float _stroke;

            public RectAnnotation(Color color, RectangleF rect, float stroke)
            {
                _color = color;
                _rect = rect;
                _stroke = stroke;
            }

            public override void Draw(Graphics g, RectangleF view, float scale, Bitmap baseImage)
            {
                RectangleF r = Map(_rect, view, scale);
                float sw = Math.Max(1f, _stroke * scale);
                using (Pen shadow = new Pen(Color.FromArgb(75, 0, 0, 0), sw + 2.4f * scale))
                using (Pen pen = new Pen(_color, sw))
                {
                    shadow.LineJoin = LineJoin.Miter;
                    pen.LineJoin = LineJoin.Miter;
                    g.DrawRectangle(shadow, r.X, r.Y, r.Width, r.Height);
                    g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                }
            }
        }

        private sealed class ArrowAnnotation : Annotation
        {
            private readonly Color _color;
            private readonly PointF _from;
            private readonly PointF _to;
            private readonly float _stroke;

            public ArrowAnnotation(Color color, PointF from, PointF to, float stroke)
            {
                _color = color;
                _from = from;
                _to = to;
                _stroke = stroke;
            }

            public override void Draw(Graphics g, RectangleF view, float scale, Bitmap baseImage)
            {
                PointF a = Map(_from, view, scale);
                PointF b = Map(_to, view, scale);
                float dx = b.X - a.X;
                float dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1.0) return;

                float sw = Math.Max(1.2f, _stroke * scale);
                float ux = (float)(dx / len);
                float uy = (float)(dy / len);
                float head = Math.Max(9f * scale, sw * 3.8f);
                float baseX = b.X - ux * head * 0.86f;
                float baseY = b.Y - uy * head * 0.86f;
                float px = -uy;
                float py = ux;
                float wing = head * 0.46f;
                PointF wingA = new PointF(baseX + px * wing, baseY + py * wing);
                PointF wingB = new PointF(baseX - px * wing, baseY - py * wing);

                using (Pen shadow = new Pen(Color.FromArgb(80, 0, 0, 0), sw + 2.2f * scale))
                using (Pen pen = new Pen(_color, sw))
                {
                    shadow.StartCap = LineCap.Round;
                    shadow.EndCap = LineCap.Round;
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawLine(shadow, a, new PointF(baseX, baseY));
                    g.DrawLine(pen, a, new PointF(baseX, baseY));
                }

                using (SolidBrush headBrush = new SolidBrush(_color))
                using (Pen shadowHead = new Pen(Color.FromArgb(80, 0, 0, 0), 1.8f * scale))
                {
                    PointF[] tri = new PointF[] { b, wingA, wingB };
                    g.FillPolygon(headBrush, tri);
                    g.DrawPolygon(shadowHead, tri);
                    g.FillPolygon(headBrush, tri);
                }
            }
        }

        private sealed class BrushAnnotation : Annotation
        {
            public readonly List<PointF> Points = new List<PointF>();
            private readonly Color _color;
            private readonly float _stroke;

            public BrushAnnotation(Color color, float stroke, PointF start)
            {
                _color = color;
                _stroke = stroke;
                Points.Add(start);
            }

            public override void Draw(Graphics g, RectangleF view, float scale, Bitmap baseImage)
            {
                if (Points.Count == 0) return;
                float sw = Math.Max(1.2f, _stroke * scale);

                if (Points.Count == 1)
                {
                    PointF p = Map(Points[0], view, scale);
                    using (SolidBrush brush = new SolidBrush(_color))
                        g.FillEllipse(brush, p.X - sw / 2f, p.Y - sw / 2f, sw, sw);
                    return;
                }

                PointF[] mapped = new PointF[Points.Count];
                for (int i = 0; i < Points.Count; i++)
                    mapped[i] = Map(Points[i], view, scale);

                using (Pen shadow = new Pen(Color.FromArgb(55, 0, 0, 0), sw + 2f * scale))
                using (Pen pen = new Pen(_color, sw))
                {
                    shadow.StartCap = LineCap.Round;
                    shadow.EndCap = LineCap.Round;
                    shadow.LineJoin = LineJoin.Round;
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    g.DrawLines(shadow, mapped);
                    g.DrawLines(pen, mapped);
                }
            }
        }

        private sealed class TextAnnotation : Annotation
        {
            private readonly string _text;
            private readonly Color _color;
            private readonly PointF _position;
            private readonly float _fontPx;

            public TextAnnotation(string text, Color color, PointF position, float fontPx)
            {
                _text = text;
                _color = color;
                _position = position;
                _fontPx = fontPx;
            }

            public override void Draw(Graphics g, RectangleF view, float scale, Bitmap baseImage)
            {
                if (string.IsNullOrEmpty(_text)) return;
                PointF p = Map(_position, view, scale);
                float px = Math.Max(6f, _fontPx * scale);
                using (Font font = UiUtil.Font(px, FontStyle.Bold))
                using (SolidBrush shadow = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
                using (SolidBrush fill = new SolidBrush(_color))
                using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
                {
                    sf.FormatFlags |= StringFormatFlags.NoWrap;
                    float off = 1.7f * scale;
                    g.DrawString(_text, font, shadow, p.X + off, p.Y + off, sf);
                    g.DrawString(_text, font, fill, p.X, p.Y, sf);
                }
            }
        }

        private sealed class MosaicAnnotation : Annotation
        {
            private readonly RectangleF _rect;
            private readonly float _block;

            public MosaicAnnotation(RectangleF rect, float block)
            {
                _rect = rect;
                _block = Math.Max(3f, block);
            }

            public override void Draw(Graphics g, RectangleF view, float scale, Bitmap baseImage)
            {
                RectangleF srcF = RectangleF.Intersect(_rect, new RectangleF(0, 0, baseImage.Width, baseImage.Height));
                if (srcF.Width < 1f || srcF.Height < 1f) return;
                int sx = (int)Math.Floor(srcF.X);
                int sy = (int)Math.Floor(srcF.Y);
                int sw = Math.Max(1, (int)Math.Ceiling(srcF.Right) - sx);
                int sh = Math.Max(1, (int)Math.Ceiling(srcF.Bottom) - sy);
                if (sx + sw > baseImage.Width) sw = baseImage.Width - sx;
                if (sy + sh > baseImage.Height) sh = baseImage.Height - sy;
                if (sw < 1 || sh < 1) return;

                int bw = Math.Max(1, (int)Math.Ceiling(sw / _block));
                int bh = Math.Max(1, (int)Math.Ceiling(sh / _block));
                using (Bitmap small = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb))
                {
                    using (Graphics sg = Graphics.FromImage(small))
                    {
                        sg.InterpolationMode = InterpolationMode.NearestNeighbor;
                        sg.PixelOffsetMode = PixelOffsetMode.Half;
                        using (ImageAttributes attrs = new ImageAttributes())
                        {
                            attrs.SetWrapMode(WrapMode.TileFlipXY);
                            sg.DrawImage(baseImage, new Rectangle(0, 0, bw, bh), sx, sy, sw, sh, GraphicsUnit.Pixel, attrs);
                        }
                    }

                    RectangleF dest = Map(new RectangleF(sx, sy, sw, sh), view, scale);
                    GraphicsState state = g.Save();
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.SmoothingMode = SmoothingMode.None;
                    g.DrawImage(small, dest, new RectangleF(0, 0, bw, bh), GraphicsUnit.Pixel);
                    g.Restore(state);
                }
            }
        }
    }
}
